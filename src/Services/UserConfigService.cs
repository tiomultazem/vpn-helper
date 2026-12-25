using System;
using System.IO;
using System.Text.Json;
using VpnHelper.Models;

namespace VpnHelper.Services;

/// <summary>
/// Mengelola pembacaan dan penulisan atomik preferensi pengguna di %LocalAppData%\VPN Helper\config.json.
/// </summary>
public class UserConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _fileLock = new();
    public string ConfigFilePath { get; }

    public UserConfigService(string fallbackDirectory)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var rootDir = string.IsNullOrWhiteSpace(localAppData) ? fallbackDirectory : localAppData;
        ConfigFilePath = Path.Combine(rootDir, "VPN Helper", "config.json");
    }

    public UserConfig LoadOrSeed(Func<UserConfig> seedFactory, out string? warning)
    {
        lock (_fileLock)
        {
            if (!File.Exists(ConfigFilePath))
            {
                var seeded = seedFactory();
                SaveInternal(seeded, out warning);
                return seeded;
            }

            try
            {
                using var fs = new FileStream(ConfigFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var loaded = JsonSerializer.Deserialize<UserConfig>(fs, JsonOptions);
                if (loaded != null)
                {
                    warning = null;
                    return loaded;
                }

                TryBackupCorruptFile();
                var reseeded = seedFactory();
                SaveInternal(reseeded, out warning);
                warning ??= "config.json kosong; dibuat ulang dari nilai awal .env.";
                return reseeded;
            }
            catch (JsonException ex)
            {
                TryBackupCorruptFile();
                var reseeded = seedFactory();
                SaveInternal(reseeded, out _);
                warning = $"config.json rusak ({ex.Message}); dibuat ulang dari nilai awal .env.";
                return reseeded;
            }
            catch (Exception ex)
            {
                warning = $"Gagal membaca config.json ({ex.Message}); menggunakan nilai .env.";
                return seedFactory();
            }
        }
    }

    public bool Save(UserConfig config, out string? warning)
    {
        ArgumentNullException.ThrowIfNull(config);

        lock (_fileLock)
        {
            return SaveInternal(config, out warning);
        }
    }

    private bool SaveInternal(UserConfig config, out string? warning)
    {
        var directory = Path.GetDirectoryName(ConfigFilePath);
        if (string.IsNullOrEmpty(directory))
        {
            warning = "Direktori config.json tidak valid.";
            return false;
        }

        var tempPath = Path.Combine(directory, $".config_{Guid.NewGuid():N}.tmp");

        try
        {
            Directory.CreateDirectory(directory);

            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(fs, config, JsonOptions);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tempPath, ConfigFilePath, overwrite: true);
            warning = null;
            return true;
        }
        catch (Exception ex)
        {
            SafeDelete(tempPath);
            warning = $"Gagal menyimpan config.json: {ex.Message}";
            return false;
        }
    }

    private void TryBackupCorruptFile()
    {
        try
        {
            if (File.Exists(ConfigFilePath))
            {
                var backupPath = $"{ConfigFilePath}.corrupt_{DateTime.UtcNow:yyyyMMddHHmmss}";
                File.Move(ConfigFilePath, backupPath, overwrite: true);
            }
        }
        catch
        {
            // Abaikan kegagalan backup agar startup tetap berjalan
        }
    }

    private static void SafeDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Abaikan kegagalan pembersihan berkas sementara
        }
    }
}
