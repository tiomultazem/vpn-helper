using System;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using VpnHelper.Models;
using VpnHelper.Services;

namespace VpnHelper.Views;

public partial class GpSamlWindow : Window
{
    private readonly ConfigService _config;
    private readonly LoggerService _logger;
    private readonly string? _startUrl;
    private readonly string? _fallbackHtml;
    private int _completed;
    private bool _usedFallback;

    public GpSamlAuthResult? AuthResult { get; private set; }
    public string? InitializationError { get; private set; }

    public GpSamlWindow(ConfigService config, LoggerService logger, string? startUrl, string? fallbackHtml)
    {
        InitializeComponent();
        _config = config;
        _logger = logger;
        _startUrl = startUrl;
        _fallbackHtml = fallbackHtml;

        Loaded += GpSamlWindow_Loaded;
    }

    private async void GpSamlWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await InitializeWebViewAsync();
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var rootDir = string.IsNullOrWhiteSpace(localAppData) ? _config.BaseDirectory : localAppData;
            var userDataFolder = Path.Combine(rootDir, "VPN Helper", "WebView2");
            Directory.CreateDirectory(userDataFolder);

            var env = await CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, userDataFolder: userDataFolder);
            await SsoWebView.EnsureCoreWebView2Async(env);

            var core = SsoWebView.CoreWebView2;
            core.Settings.IsGeneralAutofillEnabled = true;
            core.Settings.IsPasswordAutosaveEnabled = true;

            core.ServerCertificateErrorDetected += CoreWebView2_ServerCertificateErrorDetected;
            core.NavigationStarting += CoreWebView2_NavigationStarting;
            core.WebResourceResponseReceived += CoreWebView2_WebResourceResponseReceived;
            core.NavigationCompleted += CoreWebView2_NavigationCompleted;
            core.NewWindowRequested += CoreWebView2_NewWindowRequested;

            if (!string.IsNullOrWhiteSpace(_startUrl))
            {
                core.Navigate(_startUrl);
            }
            else if (!string.IsNullOrEmpty(_fallbackHtml))
            {
                _usedFallback = true;
                core.NavigateToString(PrepareAutoSubmitHtml(_fallbackHtml));
            }
            else
            {
                InitializationError = "Konten SAML GlobalProtect kosong.";
                CompleteFailure();
            }
        }
        catch (WebView2RuntimeNotFoundException)
        {
            InitializationError = "Microsoft Edge WebView2 Runtime tidak ditemukan di sistem.";
            CompleteFailure();
        }
        catch (Exception ex)
        {
            InitializationError = $"Gagal menginisialisasi WebView2: {ex.Message}";
            CompleteFailure();
        }
    }

    private void CoreWebView2_ServerCertificateErrorDetected(object? sender, CoreWebView2ServerCertificateErrorDetectedEventArgs e)
    {
        if (!_config.VerifyTls)
        {
            e.Action = CoreWebView2ServerCertificateErrorAction.AlwaysAllow;
        }
    }

    private void CoreWebView2_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.Uri))
        {
            e.Handled = true;
            SsoWebView.CoreWebView2?.Navigate(e.Uri);
        }
    }

    private void CoreWebView2_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (GpSamlParser.TryParseCallbackUri(e.Uri, out var callbackAuth) && callbackAuth != null)
        {
            e.Cancel = true;
            CompleteSuccess(callbackAuth);
            return;
        }

        if (_completed == 0 && Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri))
        {
            StatusTextBlock.Text = $"Autentikasi: {uri.Host}";
        }
    }

    private async void CoreWebView2_WebResourceResponseReceived(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        if (_completed != 0 || !IsGpResponseUri(e.Request.Uri))
        {
            return;
        }

        try
        {
            if (GpSamlParser.TryParseFromHeaders(e.Response.Headers, out var headerAuth) && headerAuth != null)
            {
                _logger.AddLog("Token GlobalProtect tertangkap dari HTTP response header.", "info", userVisible: false);
                CompleteSuccess(headerAuth);
                return;
            }

            if (e.Response.StatusCode == 200 && IsAcsOrHtmlResponse(e.Request.Uri, e.Response.Headers))
            {
                using var stream = await e.Response.GetContentAsync();
                if (stream != null)
                {
                    using var reader = new StreamReader(stream);
                    var body = await reader.ReadToEndAsync();
                    if (GpSamlParser.TryParseFromHtml(body, out var bodyAuth) && bodyAuth != null)
                    {
                        _logger.AddLog("Token GlobalProtect tertangkap dari respons HTML ACS.", "info", userVisible: false);
                        CompleteSuccess(bodyAuth);
                    }
                }
            }
        }
        catch
        {
            // Respons kosong/redirect ditangani pada NavigationCompleted
        }
    }

    private async void CoreWebView2_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_completed != 0)
        {
            return;
        }

        var currentUrl = SsoWebView.CoreWebView2?.Source ?? string.Empty;

        if (!e.IsSuccess &&
            !_usedFallback &&
            !string.IsNullOrEmpty(_fallbackHtml))
        {
            _usedFallback = true;
            SsoWebView.CoreWebView2?.NavigateToString(PrepareAutoSubmitHtml(_fallbackHtml));
            return;
        }

        if (!e.IsSuccess || !IsGpResponseUri(currentUrl) || SsoWebView.CoreWebView2 == null)
        {
            return;
        }

        try
        {
            var jsonHtml = await SsoWebView.CoreWebView2.ExecuteScriptAsync("document.documentElement ? document.documentElement.outerHTML : ''");
            var domHtml = JsonSerializer.Deserialize<string>(jsonHtml);
            if (GpSamlParser.TryParseFromHtml(domHtml, out var domAuth) && domAuth != null)
            {
                _logger.AddLog("Token GlobalProtect tertangkap dari DOM halaman ACS.", "info", userVisible: false);
                CompleteSuccess(domAuth);
            }
        }
        catch { }
    }

    private bool IsGpResponseUri(string? rawUri)
    {
        if (string.IsNullOrWhiteSpace(rawUri))
        {
            return false;
        }

        if (rawUri.Contains("/SAML20/SP/ACS", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!Uri.TryCreate(rawUri, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.AbsolutePath.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
            uri.AbsolutePath.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ||
            uri.AbsolutePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
            uri.AbsolutePath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
            uri.AbsolutePath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ||
            uri.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ||
            uri.AbsolutePath.EndsWith(".woff", StringComparison.OrdinalIgnoreCase) ||
            uri.AbsolutePath.EndsWith(".woff2", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return uri.Host.Equals(_config.GpGateway, StringComparison.OrdinalIgnoreCase) ||
               uri.Host.Equals(_config.GpHost, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAcsOrHtmlResponse(string uri, CoreWebView2HttpResponseHeaders headers)
    {
        if (uri.Contains("/SAML20/SP/ACS", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        try
        {
            if (headers.Contains("Content-Type"))
            {
                var contentType = headers.GetHeader("Content-Type");
                return contentType.Contains("text/html", StringComparison.OrdinalIgnoreCase) ||
                       contentType.Contains("xml", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch { }

        return false;
    }

    private static string PrepareAutoSubmitHtml(string html)
    {
        if (html.Contains("submit()", StringComparison.OrdinalIgnoreCase))
        {
            return html;
        }

        const string script = "<script>window.addEventListener('DOMContentLoaded',function(){var f=document.getElementById('myform')||document.forms[0];if(f)f.submit();});</script>";
        return html.Contains("</body>", StringComparison.OrdinalIgnoreCase)
            ? html.Replace("</body>", $"{script}</body>", StringComparison.OrdinalIgnoreCase)
            : html + script;
    }

    private void CompleteSuccess(GpSamlAuthResult result)
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0)
        {
            return;
        }

        AuthResult = result;
        Dispatcher.InvokeAsync(() =>
        {
            if (HoldForPasswordSaveCheckBox.IsChecked == true)
            {
                HoldForPasswordSaveCheckBox.IsEnabled = false;
                StatusTextBlock.Text = "Token tertangkap! Klik 'Save' pada pop-up sandi lalu klik 'Lanjutkan VPN'.";
                if (TryFindResource("SuccessGreenBrush") is System.Windows.Media.Brush successBrush)
                {
                    StatusTextBlock.Foreground = successBrush;
                }
                ContinueButton.Visibility = Visibility.Visible;
                return;
            }

            try
            {
                DialogResult = true;
            }
            catch
            {
                try { Close(); } catch { }
            }
        });
    }

    private void ContinueButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            DialogResult = true;
        }
        catch
        {
            try { Close(); } catch { }
        }
    }

    private void CompleteFailure()
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0)
        {
            return;
        }

        Dispatcher.InvokeAsync(() =>
        {
            try
            {
                DialogResult = false;
            }
            catch
            {
                try { Close(); } catch { }
            }
        });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        Interlocked.Exchange(ref _completed, 1);
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        try
        {
            if (SsoWebView.CoreWebView2 != null)
            {
                var core = SsoWebView.CoreWebView2;
                core.ServerCertificateErrorDetected -= CoreWebView2_ServerCertificateErrorDetected;
                core.NavigationStarting -= CoreWebView2_NavigationStarting;
                core.WebResourceResponseReceived -= CoreWebView2_WebResourceResponseReceived;
                core.NavigationCompleted -= CoreWebView2_NavigationCompleted;
                core.NewWindowRequested -= CoreWebView2_NewWindowRequested;
            }
            SsoWebView.Dispose();
        }
        catch { }

        base.OnClosed(e);
    }
}
