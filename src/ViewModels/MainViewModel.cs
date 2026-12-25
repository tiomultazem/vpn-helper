using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VpnHelper.Models;
using VpnHelper.Services;
using VpnHelper.Views;

namespace VpnHelper.ViewModels;

public partial class MainViewModel : ObservableObject
{
    public StateService State { get; }
    public LoggerService Logger { get; }
    public ConfigService Config { get; }

    private readonly GlobalProtectService _gp;
    private readonly FortinetVpnService _fortinet;
    private readonly TunnelProcessService _tunnel;
    private readonly RoutingBypassService _bypass;
    private readonly DnsManagementService _dns;
    private readonly CallbackListenerService _callback;

    public MainViewModel(
        StateService state,
        LoggerService logger,
        ConfigService config,
        GlobalProtectService gp,
        FortinetVpnService fortinet,
        TunnelProcessService tunnel,
        RoutingBypassService bypass,
        DnsManagementService dns,
        CallbackListenerService callback)
    {
        State = state;
        Logger = logger;
        Config = config;
        _gp = gp;
        _fortinet = fortinet;
        _tunnel = tunnel;
        _bypass = bypass;
        _dns = dns;
        _callback = callback;

        // Terapkan preferensi startup dari config.json sebelum listener PropertyChanged dipasang
        var isGp = Config.VpnMode.Equals("gp", StringComparison.OrdinalIgnoreCase);
        State.IsGpMode = isGp;
        State.ActiveProtocol = isGp ? "GlobalProtect" : "Fortinet";

        if (isGp)
        {
            if (Config.Automate)
            {
                Config.UpdateAutomate(false, out _);
            }
            State.AutomateMode = false;
        }
        else if (Config.Automate)
        {
            if (string.IsNullOrEmpty(Config.SsoUsername) || string.IsNullOrEmpty(Config.SsoPassword))
            {
                Logger.AddLog("Automate dilewati: SSO_USERNAME dan SSO_PASSWORD di .env belum diisi.", "warning");
            }
            else
            {
                State.AutomateMode = true;
            }
        }

        State.PropertyChanged += async (s, e) =>
        {
            if (e.PropertyName == nameof(State.AutomateMode))
            {
                if (State.AutomateMode)
                {
                    Logger.AddLog("Mode otomatis diaktifkan.", "info");
                    if (!State.IsConnected && !State.IsConnecting)
                    {
                        Logger.AddLog("Jaringan terdeteksi aktif. Melakukan autentikasi otomatis...", "info");
                        await ConnectAsync();
                    }
                }
                else
                {
                    Logger.AddLog("Mode otomatis dinonaktifkan.", "info");
                }
            }
        };
    }

    [RelayCommand]
    public async Task ConnectAsync()
    {
        if (State.IsConnecting || State.IsConnected) return;

        State.IsConnecting = true;
        State.VpnStatus = "Menghubungkan...";
        State.VpnMeta = "Menyiapkan sesi terowongan...";
        State.SsoStatus = "Meminta SSO...";
        State.SsoMeta = "Mengarahkan autentikasi...";

        try
        {
            if (State.IsGpMode)
            {
                var resumed = await _gp.TryResumeSessionAsync();
                if (!resumed)
                {
                    State.GpAuthCookie = null;
                    State.GpResumedSession = false;
                    Logger.AddLog("Membuka jendela SSO GlobalProtect...", "info");
                    var samlHtml = await _gp.GetPreloginSamlRequestHtmlAsync();
                    _callback.GpSamlHtml = samlHtml;

                    var startUrl = _callback.IsGpFormAvailable ? "http://127.0.0.1:8765/gp/saml-form" : null;
                    var authResult = await AuthenticateGpWithWebViewAsync(startUrl, samlHtml);
                    if (authResult == null)
                    {
                        State.IsConnecting = false;
                        State.VpnStatus = "Tidak Terhubung";
                        State.VpnMeta = "Login dibatalkan oleh pengguna.";
                        State.SsoStatus = "Idle";
                        State.SsoMeta = "Login GlobalProtect dibatalkan.";
                        Logger.AddLog("Login SSO GlobalProtect dibatalkan.", "warning");
                        return;
                    }

                    var username = ResolveGpUsername(authResult.Username);
                    State.GpToken = authResult.Token;
                    State.GpUsername = username;
                    State.SsoStatus = "Terautentikasi";
                    State.SsoMeta = string.IsNullOrEmpty(username) ? "Token GP diterima." : $"Token GP untuk {username}";
                    State.GatewayStatus = "Menghubungkan";
                    State.GatewayMeta = "Memulai terowongan GP...";

                    Logger.AddLog("Token GlobalProtect berhasil ditangkap. Memulai terowongan GP...", "success");

                    await _tunnel.StartTunnelAsync(
                        "gp",
                        $"{Config.GpGateway}:{Config.GpPort}",
                        authResult.Token,
                        username,
                        authResult.UserGroup
                    );
                }
            }
            else
            {
                if (!string.IsNullOrEmpty(Config.SsoUsername) && !string.IsNullOrEmpty(Config.SsoPassword))
                {
                    await _fortinet.PerformHeadlessSsoAsync();
                }
                else
                {
                    var startUrl = $"https://{Config.VpnHost}:{Config.VpnPort}/remote/saml/start";
                    Logger.AddLog($"Membuka browser untuk SSO Fortinet...", "info");
                    Process.Start(new ProcessStartInfo(startUrl) { UseShellExecute = true });
                }
            }
        }
        catch (Exception ex)
        {
            State.IsConnecting = false;
            State.VpnStatus = "Gagal Terhubung";
            State.VpnMeta = ex.Message;
            State.SsoStatus = "Gagal";
            State.SsoMeta = ex.Message;
            Logger.AddLog($"Gagal memulai VPN: {ex.Message}", "error");
        }
    }

    private async Task<GpSamlAuthResult?> AuthenticateGpWithWebViewAsync(string? startUrl, string samlHtml)
    {
        var app = System.Windows.Application.Current
            ?? throw new InvalidOperationException("Dispatcher WPF tidak tersedia.");

        return await app.Dispatcher.InvokeAsync(() =>
        {
            var dialog = new GpSamlWindow(Config, Logger, startUrl, samlHtml);
            var visibleOwner = app.Windows.OfType<MainWindow>().FirstOrDefault(w => w.IsVisible);
            if (visibleOwner != null)
            {
                dialog.Owner = visibleOwner;
            }

            var ok = dialog.ShowDialog();
            if (!string.IsNullOrEmpty(dialog.InitializationError))
            {
                throw new InvalidOperationException(dialog.InitializationError);
            }

            return ok == true ? dialog.AuthResult : null;
        });
    }

    private string ResolveGpUsername(string? samlUsername)
    {
        if (!string.IsNullOrWhiteSpace(samlUsername))
        {
            return samlUsername.Trim();
        }

        var envUser = Config.SsoUsername;
        if (string.IsNullOrWhiteSpace(envUser) ||
            envUser.Contains("hapus petik", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return envUser.Trim();
    }

    [RelayCommand]
    public void Disconnect()
    {
        if (State.AutomateMode)
        {
            Logger.AddLog("Interaksi user terdeteksi (Logout).", "info");
            SetAutomateMode(false, persist: true);
        }

        _tunnel.StopTunnel();
        _bypass.CleanupRoutes();
        _dns.RestorePhysicalAdapterDns();

        State.IsConnected = false;
        State.IsConnecting = false;
        State.AssignedIp = string.Empty;
        State.VpnStatus = "Tidak Terhubung";
        State.VpnMeta = "Tunnel belum aktif.";
        State.SsoStatus = "Idle";
        State.SsoMeta = "Belum ada callback.";
        State.GatewayStatus = "Belum Siap";
        State.GatewayMeta = "Menunggu sesi gateway.";
        Logger.AddLog("Koneksi VPN dihentikan.", "warning");
    }

    public async Task StartAutomateOnStartupAsync()
    {
        try
        {
            if (State.AutomateMode && !State.IsGpMode && !State.IsConnected && !State.IsConnecting)
            {
                Logger.AddLog("Mode otomatis aktif dari konfigurasi. Memulai autentikasi otomatis...", "info");
                await ConnectAsync();
            }
        }
        catch (Exception ex)
        {
            Logger.AddLog($"Gagal menjalankan automate saat startup: {ex.Message}", "error");
        }
    }

    [RelayCommand]
    public void SetVpnMode(string mode)
    {
        if (State.IsConnected || State.IsConnecting) return;
        var isGp = mode.Equals("gp", StringComparison.OrdinalIgnoreCase) || mode.Equals("tls", StringComparison.OrdinalIgnoreCase);
        State.IsGpMode = isGp;
        State.ActiveProtocol = isGp ? "GlobalProtect" : "Fortinet";

        if (isGp && State.AutomateMode)
        {
            State.AutomateMode = false;
        }

        var nextAutomate = isGp ? false : State.AutomateMode;
        if (!Config.UpdateState(nextAutomate, isGp ? "gp" : "forti", out var error) && !string.IsNullOrEmpty(error))
        {
            Logger.AddLog(error, "warning", userVisible: false);
        }

        Logger.AddLog($"Mode VPN dialihkan ke: {(isGp ? $"GP ({Config.GpHost})" : $"FORTI ({Config.VpnHost})")}", "info");
    }

    public void SetAutomateMode(bool enabled, bool persist = true)
    {
        if (enabled && State.IsGpMode)
        {
            Logger.AddLog("Mode Automate dinonaktifkan pada GlobalProtect.", "warning");
            if (persist)
            {
                Config.UpdateAutomate(false, out _);
            }
            State.AutomateMode = false;
            return;
        }

        if (enabled && (string.IsNullOrEmpty(Config.SsoUsername) || string.IsNullOrEmpty(Config.SsoPassword)))
        {
            Logger.AddLog("Automate gagal diaktifkan: SSO_USERNAME dan SSO_PASSWORD di .env belum diisi.", "warning");
            if (persist)
            {
                Config.UpdateAutomate(false, out _);
            }
            State.AutomateMode = false;
            return;
        }

        if (persist && !Config.UpdateAutomate(enabled, out var error) && !string.IsNullOrEmpty(error))
        {
            Logger.AddLog(error, "warning", userVisible: false);
        }

        State.AutomateMode = enabled;
    }

    [RelayCommand]
    public void ToggleAutomate() => SetAutomateMode(!State.AutomateMode);

    [RelayCommand]
    public void CopyLogs()
    {
        try
        {
            var sb = new StringBuilder();
            foreach (var log in Logger.Logs)
            {
                sb.AppendLine(log.FormattedText);
            }
            System.Windows.Clipboard.SetText(sb.ToString());
            Logger.AddLog("Riwayat log berhasil disalin ke clipboard.", "info");
        }
        catch { }
    }

    [RelayCommand]
    public void ClearLogs() => Logger.ClearLogs();

    [RelayCommand]
    public async Task RefreshBypassAsync()
    {
        if (!State.IsConnected)
        {
            Logger.AddLog("VPN belum aktif. Refresh rute hanya berlaku saat terhubung.", "warning");
            return;
        }

        Logger.AddLog("Memperbarui rute bypass split-tunnel...", "info");
        await _bypass.ApplyBypassRoutesAsync();
    }
}