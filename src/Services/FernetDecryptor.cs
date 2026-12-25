using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace VpnHelper.Services;

public static class FernetDecryptor
{
#if MITRA_BUILD
    /// <summary>
    /// Mendekripsi konfigurasi internal yang tersimpan dalam format terenkripsi AES-256 (RAM only).
    /// </summary>
    public static string GetMitraDecryptedEnv()
    {
        if (string.IsNullOrEmpty(MitraPayload.EncryptedBase64) || string.IsNullOrEmpty(MitraPayload.Secret))
        {
            return string.Empty;
        }

        try
        {
            var combined = Convert.FromBase64String(MitraPayload.EncryptedBase64);
            if (combined.Length < 32)
            {
                return string.Empty;
            }

            var key = SHA256.HashData(Encoding.UTF8.GetBytes(MitraPayload.Secret));
            var iv = combined.AsSpan(0, 16).ToArray();
            var cipherOffset = 16;
            var cipherLength = combined.Length - 16;

            using var aes = Aes.Create();
            aes.Key = key;
            aes.IV = iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;

            using var decryptor = aes.CreateDecryptor();
            var decryptedBytes = decryptor.TransformFinalBlock(combined, cipherOffset, cipherLength);
            return Encoding.UTF8.GetString(decryptedBytes);
        }
        catch
        {
            return string.Empty;
        }
    }
#endif

    /// <summary>
    /// Mendekripsi berkas .env.enc (format Fernet) menggunakan kunci SHA256 dari jawaban pengguna tanpa kunci hardcoded.
    /// </summary>
    public static bool TryDecryptEnvFile(string answer, string baseDir, out string errorMessage)
    {
        errorMessage = string.Empty;
        var envPath = Path.Combine(baseDir, ".env");
        var encPath = Path.Combine(baseDir, ".env.enc");

        if (!File.Exists(encPath))
        {
            errorMessage = "Berkas .env.enc tidak ditemukan di direktori aplikasi.";
            return false;
        }

        var cleanAnswer = answer.Trim().ToLowerInvariant();

        try
        {
            var tokenString = File.ReadAllText(encPath, Encoding.UTF8).Trim();
            var tokenBytes = Base64UrlDecode(tokenString);

            if (tokenBytes.Length >= 57 && tokenBytes[0] == 0x80)
            {
                var sha256 = SHA256.HashData(Encoding.UTF8.GetBytes(cleanAnswer));
                var signingKey = sha256.AsSpan(0, 16).ToArray();
                var encryptionKey = sha256.AsSpan(16, 16).ToArray();

                var payloadLength = tokenBytes.Length - 32;
                using var hmac = new HMACSHA256(signingKey);
                var computedHmac = hmac.ComputeHash(tokenBytes, 0, payloadLength);
                var expectedHmac = tokenBytes.AsSpan(payloadLength, 32);

                if (CryptographicOperations.FixedTimeEquals(computedHmac, expectedHmac))
                {
                    var iv = tokenBytes.AsSpan(9, 16).ToArray();
                    var ciphertextOffset = 25;
                    var cipherLength = payloadLength - ciphertextOffset;

                    using var aes = Aes.Create();
                    aes.Key = encryptionKey;
                    aes.IV = iv;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;

                    using var decryptor = aes.CreateDecryptor();
                    var decryptedBytes = decryptor.TransformFinalBlock(tokenBytes, ciphertextOffset, cipherLength);

                    File.WriteAllBytes(envPath, decryptedBytes);
                    return true;
                }
            }
        }
        catch
        {
            // Token tidak valid atau gagal didekripsi
        }

        errorMessage = "Jawaban salah atau berkas .env.enc tidak dapat didekripsi.";
        return false;
    }

    private static byte[] Base64UrlDecode(string input)
    {
        var output = input.Trim().Replace('-', '+').Replace('_', '/');
        switch (output.Length % 4)
        {
            case 2: output += "=="; break;
            case 3: output += "="; break;
        }
        return Convert.FromBase64String(output);
    }
}
