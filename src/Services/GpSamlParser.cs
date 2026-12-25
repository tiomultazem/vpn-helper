using System;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using VpnHelper.Models;

namespace VpnHelper.Services;

/// <summary>
/// Mengekstrak prelogin-cookie / portal-userauthcookie dan username dari header, HTML, atau URI callback GlobalProtect.
/// </summary>
public static partial class GpSamlParser
{
    private const string GatewayUserGroup = "gateway:prelogin-cookie";
    private const string PortalUserGroup = "portal:portal-userauthcookie";

    [GeneratedRegex(@"globalprotectcallback:([^\s""'<>]+)", RegexOptions.IgnoreCase)]
    private static partial Regex RegexCallbackUri();

    [GeneratedRegex(@"<prelogin-cookie>\s*([^<]+?)\s*</prelogin-cookie>", RegexOptions.IgnoreCase)]
    private static partial Regex RegexPreloginCookie();

    [GeneratedRegex(@"<portal-userauthcookie>\s*([^<]+?)\s*</portal-userauthcookie>", RegexOptions.IgnoreCase)]
    private static partial Regex RegexPortalCookie();

    [GeneratedRegex(@"<saml-username>\s*([^<]+?)\s*</saml-username>", RegexOptions.IgnoreCase)]
    private static partial Regex RegexSamlUsername();

    [GeneratedRegex(@"<saml-auth-status>\s*([^<]+?)\s*</saml-auth-status>", RegexOptions.IgnoreCase)]
    private static partial Regex RegexSamlAuthStatus();

    public static bool TryParseFromHeaders(CoreWebView2HttpResponseHeaders headers, out GpSamlAuthResult? result)
    {
        result = null;

        var status = TryGetHeader(headers, "saml-auth-status");
        if (!string.IsNullOrWhiteSpace(status) && status.Trim() is "0" or "false")
        {
            return false;
        }

        var username = CleanValue(TryGetHeader(headers, "saml-username"));

        var preloginCookie = CleanValue(TryGetHeader(headers, "prelogin-cookie"));
        if (IsValidToken(preloginCookie))
        {
            result = new GpSamlAuthResult(preloginCookie!, username, GatewayUserGroup);
            return true;
        }

        var portalCookie = CleanValue(TryGetHeader(headers, "portal-userauthcookie"));
        if (IsValidToken(portalCookie))
        {
            result = new GpSamlAuthResult(portalCookie!, username, PortalUserGroup);
            return true;
        }

        return false;
    }

    public static bool TryParseFromHtml(string? html, out GpSamlAuthResult? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(html))
        {
            return false;
        }

        var statusMatch = RegexSamlAuthStatus().Match(html);
        if (statusMatch.Success && statusMatch.Groups[1].Value.Trim() is "0" or "false")
        {
            return false;
        }

        var usernameMatch = RegexSamlUsername().Match(html);
        var username = usernameMatch.Success ? CleanValue(WebUtility.HtmlDecode(usernameMatch.Groups[1].Value)) : null;

        var preloginMatch = RegexPreloginCookie().Match(html);
        if (preloginMatch.Success)
        {
            var token = CleanValue(WebUtility.HtmlDecode(preloginMatch.Groups[1].Value));
            if (IsValidToken(token))
            {
                result = new GpSamlAuthResult(token!, username, GatewayUserGroup);
                return true;
            }
        }

        var portalMatch = RegexPortalCookie().Match(html);
        if (portalMatch.Success)
        {
            var token = CleanValue(WebUtility.HtmlDecode(portalMatch.Groups[1].Value));
            if (IsValidToken(token))
            {
                result = new GpSamlAuthResult(token!, username, PortalUserGroup);
                return true;
            }
        }

        var cbMatch = RegexCallbackUri().Match(html);
        if (cbMatch.Success && TryParseCallbackUri($"globalprotectcallback:{cbMatch.Groups[1].Value}", out var cbResult))
        {
            result = string.IsNullOrEmpty(cbResult!.Username) && !string.IsNullOrEmpty(username)
                ? cbResult with { Username = username }
                : cbResult;
            return true;
        }

        return false;
    }

    public static bool TryParseCallbackUri(string? uri, out GpSamlAuthResult? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(uri) || !uri.StartsWith("globalprotectcallback:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var payload = uri["globalprotectcallback:".Length..].Trim().TrimStart('/');
        try
        {
            payload = Uri.UnescapeDataString(payload);
        }
        catch { }

        if (!IsValidToken(payload))
        {
            return false;
        }

        if (payload.Contains("<prelogin-cookie>", StringComparison.OrdinalIgnoreCase) ||
            payload.Contains("<portal-userauthcookie>", StringComparison.OrdinalIgnoreCase))
        {
            return TryParseFromHtml(payload, out result);
        }

        try
        {
            var decodedBytes = Convert.FromBase64String(payload);
            var decodedText = Encoding.UTF8.GetString(decodedBytes);
            if ((decodedText.Contains("<prelogin-cookie>", StringComparison.OrdinalIgnoreCase) ||
                 decodedText.Contains("<portal-userauthcookie>", StringComparison.OrdinalIgnoreCase)) &&
                TryParseFromHtml(decodedText, out result))
            {
                return true;
            }
        }
        catch
        {
            // Payload adalah token mentah, bukan XML terenkode Base64
        }

        result = new GpSamlAuthResult(payload, null, GatewayUserGroup);
        return true;
    }

    private static string? TryGetHeader(CoreWebView2HttpResponseHeaders headers, string name)
    {
        try
        {
            return headers.Contains(name) ? headers.GetHeader(name) : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? CleanValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Trim();
    }

    private static bool IsValidToken(string? token) =>
        !string.IsNullOrWhiteSpace(token) &&
        !token.Equals("empty", StringComparison.OrdinalIgnoreCase);
}
