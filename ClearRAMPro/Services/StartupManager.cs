using System;
using System.Diagnostics;
using ClearRAMPro.Core;
using Microsoft.Win32;

namespace ClearRAMPro.Services;

/// <summary>
/// Inicialização com o Windows.
///  • Elevado: cria tarefa agendada "ao fazer logon" com privilégios mais altos
///    (abre já como admin, sem prompt UAC — padrão de utilitários premium).
///  • Não elevado: usa HKCU\...\Run (abre em modo limitado).
/// </summary>
public static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "ClearRAMPro";
    private const string TaskName = "ClearRAMPro_Startup";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            if (key?.GetValue(RunValueName) is string)
                return true;
        }
        catch
        {
            // ignora
        }

        return TaskExists();
    }

    public static bool SetEnabled(bool enable, out string? error)
    {
        error = null;
        try
        {
            string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Caminho do executável indisponível.");

            if (enable)
            {
                if (PrivilegeManager.IsElevated && CreateTask(exe))
                {
                    DeleteRunKey();
                    return true;
                }

                using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
                key.SetValue(RunValueName, $"\"{exe}\" --tray");
                return true;
            }

            DeleteRunKey();
            if (TaskExists() && RunSchtasks($"/Delete /F /TN \"{TaskName}\"") != 0)
            {
                error = "A tarefa agendada foi criada como administrador. Abra o ClearRAM Pro como administrador para removê-la.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Logger.Error("Falha ao alterar inicialização com o Windows.", ex);
            return false;
        }
    }

    private static bool CreateTask(string exe)
    {
        string user = $"{Environment.UserDomainName}\\{Environment.UserName}";
        string args = $"/Create /F /TN \"{TaskName}\" /TR \"\\\"{exe}\\\" --tray\" /SC ONLOGON /RU \"{user}\" /RL HIGHEST /DELAY 0000:10";
        return RunSchtasks(args) == 0;
    }

    private static bool TaskExists() => RunSchtasks($"/Query /TN \"{TaskName}\"") == 0;

    private static void DeleteRunKey()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        key?.DeleteValue(RunValueName, throwOnMissingValue: false);
    }

    private static int RunSchtasks(string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("schtasks.exe", arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });

            if (process == null)
                return -1;

            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            return process.WaitForExit(10_000) ? process.ExitCode : -1;
        }
        catch
        {
            return -1;
        }
    }
}
