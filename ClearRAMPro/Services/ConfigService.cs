using System;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClearRAMPro.Core;
using ClearRAMPro.Models;

namespace ClearRAMPro.Services;

/// <summary>Leitura/gravação atômica do config.json em %AppData%\ClearRAMPro\.</summary>
public static class ConfigService
{
    public static string AppDataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClearRAMPro");

    public static string ConfigPath => Path.Combine(AppDataDirectory, "config.json");

    private static readonly object SaveLock = new();

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static AppConfig Load(bool createIfMissing = true)
    {
        AppConfig config;
        try
        {
            if (File.Exists(ConfigPath))
            {
                string json = File.ReadAllText(ConfigPath);
                config = JsonSerializer.Deserialize<AppConfig>(json, Options) ?? new AppConfig();
            }
            else
            {
                config = new AppConfig();
                if (createIfMissing)
                {
                    config.Normalize(ProcessFilter.NormalizeName);
                    Save(config);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"config.json inválido; usando padrões. ({ex.Message})");
            TryBackupCorrupt();
            config = new AppConfig();
        }

        config.Normalize(ProcessFilter.NormalizeName);
        return config;
    }

    public static void Save(AppConfig config)
    {
        lock (SaveLock)
        {
            Directory.CreateDirectory(AppDataDirectory);
            string tmp = ConfigPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(config, Options));
            File.Move(tmp, ConfigPath, overwrite: true);
        }
    }

    private static void TryBackupCorrupt()
    {
        try
        {
            if (File.Exists(ConfigPath))
                File.Copy(ConfigPath, ConfigPath + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
        }
        catch
        {
            // melhor esforço
        }
    }
}
