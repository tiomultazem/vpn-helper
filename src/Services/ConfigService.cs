using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using VpnHelper.Models;

namespace VpnHelper.Services;

public class ConfigService
{
    private const string DefaultBypassDomains = "*.google.com;*.youtube.com;*.cloudflare.com;*.github.com";

    private readonly Dictionary<string, string> _envVars = new(StringComparer.OrdinalIgnoreCase);
    private readonly UserConfigService _userConfigService;
    private readonly UserConfig _userConfig;
    private readonly object _userConfigLock = new();

    public string BaseDirectory { get; }
    public string UserConfigPath => _userConfigService.ConfigFilePath;
    public string? UserConfigWarning { get; private set; }

    public static string ResolveBaseDirectory()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, ".env")) || File.Exists(Path.Combine(dir.FullName, ".env.enc")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        return AppDomain.CurrentDomain.BaseDirectory;
    }

    public ConfigService()
    {
        BaseDirectory = ResolveBaseDirectory();
        InitConfiguration();
        _userConfigService = new UserConfigService(BaseDirectory);
        _userConfig = _userConfigService.LoadOrSeed(BuildInitialUserConfigFromEnv, out var loadWarning);
        UserConfigWarning = loadWarning;
    }

    private void InitConfiguration()
    {
#if MITRA_BUILD
        // 1. Versi Mitra: Dekripsi payload terenkripsi AES langsung ke memori (RAM)
        var decryptedEnv = FernetDecryptor.GetMitraDecryptedEnv();
        if (!string.IsNullOrWhiteSpace(decryptedEnv))
        {
            ParseEnvString(decryptedEnv);
        }

        // Jika terdapat file .env fisik di folder kerja, izinkan untuk menimpa konfigurasi
        LoadDotEnv();
#else
        // 2. Versi Production: Memuat file fisik .env dari disk
        LoadDotEnv();
#endif
    }

    private void ParseEnvString(string content)
    {
        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var trimmed = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || trimmed.StartsWith('#') || !trimmed.Contains('='))
            {
                continue;
            }

            var parts = trimmed.Split('=', 2);
            var key = parts[0].Trim();
            var val = parts[1].Trim().Trim('"', '\'');
            _envVars[key] = val;
        }
    }

    private void LoadDotEnv()
    {
        var envPath = Path.Combine(BaseDirectory, ".env");
        if (!File.Exists(envPath))
        {
            return;
        }

        foreach (var line in File.ReadAllLines(envPath, Encoding.UTF8))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || trimmed.StartsWith('#') || !trimmed.Contains('='))
            {
                continue;
            }

            var parts = trimmed.Split('=', 2);
            var key = parts[0].Trim();
            var val = parts[1].Trim().Trim('"', '\'');
            _envVars[key] = val;
        }
    }

    public string Get(string key, string defaultValue = "")
    {
        return _envVars.TryGetValue(key, out var val) ? val : defaultValue;
    }

    public int GetInt(string key, int defaultValue = 0)
    {
        var val = Get(key);
        return int.TryParse(val, out var res) ? res : defaultValue;
    }

    public bool GetBool(string key, bool defaultValue = false)
    {
        var val = Get(key).ToLowerInvariant();
        if (string.IsNullOrEmpty(val)) return defaultValue;
        return val is "true" or "1" or "yes" or "on";
    }

    public string[] GetList(string key, string defaultValue = "", char separator = ';')
    {
        var val = Get(key, defaultValue);
        return val.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    // Preferensi Pengguna (%LocalAppData%\VPN Helper\config.json, dengan seed awal dari .env)
    public bool Automate
    {
        get { lock (_userConfigLock) return _userConfig.Automate ?? GetBool("automate", false); }
    }

    public string VpnMode
    {
        get { lock (_userConfigLock) return NormalizeVpnMode(_userConfig.VpnMode ?? Get("vpn_mode", Get("openconnect_protocol", "forti"))); }
    }

    // Properti Umum
    public string AppHost => Get("app_host", "127.0.0.1");
    public int AppPort => GetInt("app_port", 5000);
    public bool AppDebug => GetBool("app_debug", false);
    public string OpenConnectPath
    {
        get { lock (_userConfigLock) return _userConfig.OpenConnectPath ?? Get("openconnect_path", ""); }
    }
    public string[] OpenConnectSearchPaths => GetList("openconnect_search_paths", "C:\\Program Files\\OpenConnect-GUI\\openconnect.exe;C:\\Program Files (x86)\\OpenConnect-GUI\\openconnect.exe;C:\\Program Files\\OpenConnect\\openconnect.exe");
    public string TunnelInterface
    {
        get { lock (_userConfigLock) return !string.IsNullOrWhiteSpace(_userConfig.TunnelInterface) ? _userConfig.TunnelInterface : Get("tunnel_interface", "VPN Helper"); }
    }
    public bool VerifyTls
    {
        get { lock (_userConfigLock) return _userConfig.VerifyTls ?? GetBool("verify_tls", false); }
    }

    // Kredensial & Konfigurasi Fortinet (Kredensial selalu dari .env / payload terenkripsi)
    public string VpnHost => Get("vpn_host", "vpn.example.com");
    public int VpnPort => GetInt("vpn_port", 443);
    public string SsoUsername => Get("sso_username", "");
    public string SsoPassword => Get("sso_password", "");

    // Konfigurasi GlobalProtect
    public string GpHost => Get("gp_host", "gp.example.com");
    public int GpPort => GetInt("gp_port", 443);
    public string GpGateway => Get("gp_gateway", "gp-gw.example.com");

    // Konfigurasi DNS Tunnel (dibaca dari .env / .env.enc)
    public string[] DnsServers => GetList("dns_servers", Get("ping_target", ""));
    public string DnsSuffix => Get("dns_suffix", "");

    // Konfigurasi Split-Tunnel Bypass
    public bool BypassEnabled
    {
        get { lock (_userConfigLock) return _userConfig.BypassEnabled ?? GetBool("bypass_enabled", true); }
    }
    public string[] BypassDomains
    {
        get { lock (_userConfigLock) return _userConfig.BypassDomains ?? GetList("bypass_domains", DefaultBypassDomains); }
    }
    public string[] BypassSubnets => GetList("bypass_subnets", "10.0.0.0/8;172.16.0.0/12;192.168.0.0/16");

    public bool UpdateAutomate(bool enabled, out string? error) =>
        UpdateUserConfig(cfg => cfg.Automate = enabled, out error);

    public bool UpdateVpnMode(string mode, out string? error) =>
        UpdateUserConfig(cfg => cfg.VpnMode = NormalizeVpnMode(mode), out error);

    public bool UpdateState(bool automate, string mode, out string? error) =>
        UpdateUserConfig(cfg =>
        {
            cfg.Automate = automate;
            cfg.VpnMode = NormalizeVpnMode(mode);
        }, out error);

    public static string NormalizeVpnMode(string? mode)
    {
        if (!string.IsNullOrWhiteSpace(mode) &&
            (mode.Equals("gp", StringComparison.OrdinalIgnoreCase) ||
             mode.Equals("tls", StringComparison.OrdinalIgnoreCase)))
        {
            return "gp";
        }
        return "forti";
    }

    private UserConfig BuildInitialUserConfigFromEnv()
    {
        return new UserConfig
        {
            Automate = GetBool("automate", false),
            VpnMode = NormalizeVpnMode(Get("vpn_mode", Get("openconnect_protocol", "forti"))),
            BypassEnabled = GetBool("bypass_enabled", true),
            BypassDomains = GetList("bypass_domains", DefaultBypassDomains),
            VerifyTls = GetBool("verify_tls", false),
            TunnelInterface = Get("tunnel_interface", "VPN Helper"),
            OpenConnectPath = Get("openconnect_path", "")
        };
    }

    private bool UpdateUserConfig(Action<UserConfig> mutate, out string? error)
    {
        lock (_userConfigLock)
        {
            mutate(_userConfig);
            var ok = _userConfigService.Save(_userConfig, out error);
            UserConfigWarning = error;
            return ok;
        }
    }
}
