using System;
using System.IO;

namespace ClearRAMPro.Services;

/// <summary>Log em arquivo leve, com rotação em 1 MB: %AppData%\ClearRAMPro\logs\clearram.log.</summary>
public static class Logger
{
    private const long MaxSizeBytes = 1024 * 1024;
    private static readonly object Sync = new();

    public static string LogDirectory => Path.Combine(ConfigService.AppDataDirectory, "logs");
    public static string LogPath => Path.Combine(LogDirectory, "clearram.log");

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex == null ? message : $"{message} {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex.StackTrace}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(LogDirectory);
                var info = new FileInfo(LogPath);
                if (info.Exists && info.Length > MaxSizeBytes)
                    File.Move(LogPath, LogPath + ".1", overwrite: true);

                File.AppendAllText(LogPath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] [pid {Environment.ProcessId}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Log nunca deve derrubar o app (ex.: arquivo bloqueado por outra instância).
        }
    }
}
