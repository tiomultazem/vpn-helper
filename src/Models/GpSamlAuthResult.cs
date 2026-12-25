namespace VpnHelper.Models;

/// <summary>
/// Hasil ekstraksi token SAML GlobalProtect dari respons ACS.
/// </summary>
public record GpSamlAuthResult(
    string Token,
    string? Username,
    string UserGroup
);
