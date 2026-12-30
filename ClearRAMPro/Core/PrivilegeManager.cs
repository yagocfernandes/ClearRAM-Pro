using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace ClearRAMPro.Core;

/// <summary>
/// Gerencia elevação (UAC) e habilitação de privilégios de token necessários para
/// operações de memória de sistema (Standby List, cache de arquivos, combinação de páginas).
/// </summary>
public static class PrivilegeManager
{
    private static readonly ConcurrentDictionary<string, bool> EnabledCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<bool> Elevated = new(ComputeIsElevated);

    /// <summary>True quando o processo roda com token de administrador (elevado).</summary>
    public static bool IsElevated => Elevated.Value;

    private static bool ComputeIsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Habilita um privilégio no token do processo atual. Retorna false se o token
    /// não possui o privilégio (ex.: processo não elevado).
    /// </summary>
    public static bool EnablePrivilege(string privilegeName)
    {
        if (EnabledCache.TryGetValue(privilegeName, out bool cached) && cached)
            return true;

        bool ok = TryEnable(privilegeName);
        EnabledCache[privilegeName] = ok;
        return ok;
    }

    private static bool TryEnable(string privilegeName)
    {
        if (!Win32Native.OpenProcessToken(Win32Native.GetCurrentProcess(),
                Win32Native.TOKEN_ADJUST_PRIVILEGES | Win32Native.TOKEN_QUERY, out nint token))
            return false;

        try
        {
            if (!Win32Native.LookupPrivilegeValue(null, privilegeName, out var luid))
                return false;

            var tp = new Win32Native.TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = Win32Native.SE_PRIVILEGE_ENABLED,
            };

            if (!Win32Native.AdjustTokenPrivileges(token, false, ref tp, 0, nint.Zero, nint.Zero))
                return false;

            // AdjustTokenPrivileges retorna TRUE mesmo quando o privilégio não existe no token.
            return Marshal.GetLastWin32Error() != Win32Native.ERROR_NOT_ALL_ASSIGNED;
        }
        finally
        {
            Win32Native.CloseHandle(token);
        }
    }

    /// <summary>Habilita todos os privilégios usados pelo motor. Retorna o status de cada um.</summary>
    public static IReadOnlyDictionary<string, bool> EnableOptimizationPrivileges() => new Dictionary<string, bool>
    {
        [Win32Native.SE_INCREASE_QUOTA_NAME] = EnablePrivilege(Win32Native.SE_INCREASE_QUOTA_NAME),
        [Win32Native.SE_PROF_SINGLE_PROCESS_NAME] = EnablePrivilege(Win32Native.SE_PROF_SINGLE_PROCESS_NAME),
        [Win32Native.SE_DEBUG_NAME] = EnablePrivilege(Win32Native.SE_DEBUG_NAME),
    };

    /// <summary>
    /// Reinicia o executável atual com elevação (prompt UAC). Retorna false se o usuário cancelar.
    /// </summary>
    public static bool RestartElevated(string arguments)
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
            return false;

        try
        {
            Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = arguments,
            });
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Win32Native.ERROR_CANCELLED)
        {
            return false;
        }
    }
}
