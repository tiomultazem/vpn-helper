using System.Text.Json.Serialization;

namespace VpnHelper.Models;

/// <summary>
/// Preferensi aplikasi non-kredensial yang disimpan di %LocalAppData%\VPN Helper\config.json.
/// </summary>
public class UserConfig
{
    [JsonPropertyName("automate")]
    public bool? Automate { get; set; }

    [JsonPropertyName("vpn_mode")]
    public string? VpnMode { get; set; }

    [JsonPropertyName("bypass_enabled")]
    public bool? BypassEnabled { get; set; }

    [JsonPropertyName("bypass_domains")]
    public string[]? BypassDomains { get; set; }

    [JsonPropertyName("verify_tls")]
    public bool? VerifyTls { get; set; }

    [JsonPropertyName("tunnel_interface")]
    public string? TunnelInterface { get; set; }

    [JsonPropertyName("openconnect_path")]
    public string? OpenConnectPath { get; set; }
}
