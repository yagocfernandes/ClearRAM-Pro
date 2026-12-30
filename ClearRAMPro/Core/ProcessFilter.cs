using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using ClearRAMPro.Models;

namespace ClearRAMPro.Core;

/// <summary>Resultado da avaliação de proteção de um processo.</summary>
public readonly record struct ProtectionDecision(bool IsProtected, ProtectionReason Reason)
{
    public static readonly ProtectionDecision Allowed = new(false, ProtectionReason.None);
}

/// <summary>
/// Inteligência de proteção: decide quais processos NUNCA devem ser compactados.
/// Regras (em ordem de prioridade):
///  1. Processos críticos do sistema (kernel, sessão, segurança, áudio, compositor).
///  2. Whitelist do usuário.
///  3. Aplicativo em primeiro plano (janela em foco, incluindo apps UWP hospedados).
///  4. (Modo Seguro) Qualquer processo com janela visível na área de trabalho.
/// O filtro captura o estado das janelas no momento da construção: crie um por operação.
/// </summary>
public sealed class ProcessFilter
{
    /// <summary>
    /// Processos cujo trim causaria travamentos perceptíveis, falhas de áudio/vídeo,
    /// ou que pertencem ao núcleo/segurança do sistema.
    /// </summary>
    private static readonly HashSet<string> CriticalProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle", "System", "Registry", "Memory Compression", "Secure System",
        "smss", "csrss", "wininit", "winlogon", "services", "lsass", "LsaIso",
        "dwm",              // compositor de janelas: trim = stutter na interface
        "audiodg",          // motor de áudio: trim = estalos/cortes
        "fontdrvhost",
        "MsMpEng", "NisSrv", "MpDefenderCoreService", "SecurityHealthService", "SgrmBroker",
        "vmmem", "vmmemWSL", "vmwp", // máquinas virtuais / WSL2 / Hyper-V
    };

    private static readonly int CurrentPid = Environment.ProcessId;
    private readonly HashSet<string> _whitelist;
    private readonly HashSet<int> _foregroundPids = new();
    private readonly HashSet<int> _visibleWindowPids = new();
    private readonly bool _protectVisibleWindows;

    public ProcessFilter(IEnumerable<string>? whitelist, bool protectForeground, bool protectVisibleWindows)
    {
        _whitelist = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (whitelist != null)
        {
            foreach (string entry in whitelist)
            {
                string normalized = NormalizeName(entry);
                if (normalized.Length > 0)
                    _whitelist.Add(normalized);
            }
        }

        _protectVisibleWindows = protectVisibleWindows;

        if (protectForeground)
            CaptureForegroundProcesses();

        if (protectVisibleWindows)
            CaptureVisibleWindowProcesses();
    }

    public IReadOnlyCollection<int> ForegroundPids => _foregroundPids;

    public static bool IsCritical(string processName) => CriticalProcesses.Contains(processName);

    /// <summary>Normaliza "C:\x\Chrome.EXE" / "chrome.exe" / " chrome " para "chrome".</summary>
    public static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;

        string trimmed = name.Trim().Trim('"');
        if (trimmed.IndexOfAny(new[] { '\\', '/' }) >= 0)
            trimmed = Path.GetFileName(trimmed);

        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];

        return trimmed.Trim();
    }

    public bool IsWhitelisted(string processName) => _whitelist.Contains(processName);

    public ProtectionDecision Evaluate(int pid, string processName)
    {
        if (pid <= 4 || pid == CurrentPid || IsCritical(processName))
            return new ProtectionDecision(true, ProtectionReason.Critical);

        if (_whitelist.Contains(processName))
            return new ProtectionDecision(true, ProtectionReason.Whitelist);

        if (_foregroundPids.Contains(pid))
            return new ProtectionDecision(true, ProtectionReason.Foreground);

        if (_protectVisibleWindows && _visibleWindowPids.Contains(pid))
            return new ProtectionDecision(true, ProtectionReason.VisibleWindow);

        return ProtectionDecision.Allowed;
    }

    private void CaptureForegroundProcesses()
    {
        nint hwnd = Win32Native.GetForegroundWindow();
        if (hwnd == nint.Zero)
            return;

        Win32Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0)
            return;

        _foregroundPids.Add((int)pid);

        // Apps UWP/WinUI são hospedados pelo ApplicationFrameHost: o processo real
        // é dono de uma janela filha. Protegemos ambos.
        if (string.Equals(TryGetProcessName((int)pid), "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            Win32Native.EnumChildWindows(hwnd, (child, _) =>
            {
                Win32Native.GetWindowThreadProcessId(child, out uint childPid);
                if (childPid != 0 && childPid != pid)
                    _foregroundPids.Add((int)childPid);
                return true;
            }, nint.Zero);
        }
    }

    private void CaptureVisibleWindowProcesses()
    {
        Win32Native.EnumWindows((hwnd, _) =>
        {
            if (!Win32Native.IsWindowVisible(hwnd) || Win32Native.GetWindowTextLength(hwnd) == 0)
                return true;

            // Ignora janelas "cloaked" (apps UWP suspensos, outras áreas de trabalho virtuais).
            if (Win32Native.DwmGetWindowAttribute(hwnd, Win32Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            Win32Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != 0)
                _visibleWindowPids.Add((int)pid);
            return true;
        }, nint.Zero);
    }

    private static string? TryGetProcessName(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch
        {
            return null;
        }
    }
}
