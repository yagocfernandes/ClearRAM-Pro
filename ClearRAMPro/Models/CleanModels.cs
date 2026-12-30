using System;
using System.Collections.Generic;
using System.Linq;

namespace ClearRAMPro.Models;

/// <summary>Perfis de otimização.</summary>
public enum CleanMode
{
    /// <summary>Só processos em segundo plano + Standby de baixa prioridade.</summary>
    Safe = 0,

    /// <summary>Recomendado: todos os processos não protegidos + listas de sistema.</summary>
    Balanced = 1,

    /// <summary>Equilibrado + Memory Combining + processos pequenos.</summary>
    Aggressive = 2,
}

public static class CleanModeInfo
{
    public static string DisplayName(CleanMode mode) => mode switch
    {
        CleanMode.Safe => "Seguro",
        CleanMode.Aggressive => "Agressivo",
        _ => "Equilibrado",
    };

    public static string Description(CleanMode mode) => mode switch
    {
        CleanMode.Safe =>
            "Compacta apenas processos em segundo plano (sem janela visível) e libera somente o cache de baixa prioridade. Impacto zero na fluidez dos apps abertos.",
        CleanMode.Aggressive =>
            "Liberação máxima: tudo do modo Equilibrado + deduplicação de páginas idênticas (Memory Combining) e compactação até de processos pequenos. Pode gerar leituras de disco momentâneas.",
        _ =>
            "Recomendado. Compacta todos os processos não protegidos, grava a lista modificada e esvazia o cache de arquivos e a Standby List. O app em foco e a whitelist são preservados.",
    };

    public static bool TryParse(string? text, out CleanMode mode)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "safe": case "seguro": case "light": case "1":
                mode = CleanMode.Safe; return true;
            case "balanced": case "equilibrado": case "normal": case "default": case "2":
                mode = CleanMode.Balanced; return true;
            case "aggressive": case "agressivo": case "max": case "full": case "3":
                mode = CleanMode.Aggressive; return true;
            default:
                mode = CleanMode.Balanced; return false;
        }
    }
}

/// <summary>Parâmetros de uma execução de limpeza.</summary>
public sealed class CleanOptions
{
    public CleanMode Mode { get; init; }
    public IReadOnlyCollection<string> Whitelist { get; init; } = Array.Empty<string>();
    public bool ProtectForeground { get; init; } = true;
    public bool ProtectVisibleWindows { get; init; }
    public bool TrimWorkingSets { get; init; } = true;
    public long MinWorkingSetBytes { get; init; }
    public bool FlushFileCache { get; init; }
    public bool FlushModifiedList { get; init; }
    public bool PurgeStandby { get; init; }
    public bool LowPriorityStandbyOnly { get; init; }
    public bool CombineMemory { get; init; }

    public static CleanOptions FromMode(CleanMode mode, IEnumerable<string>? whitelist, bool protectForeground)
    {
        var list = (whitelist ?? Enumerable.Empty<string>()).ToArray();
        return mode switch
        {
            CleanMode.Safe => new CleanOptions
            {
                Mode = mode,
                Whitelist = list,
                ProtectForeground = protectForeground,
                ProtectVisibleWindows = true,
                MinWorkingSetBytes = 16L * 1024 * 1024,
                PurgeStandby = true,
                LowPriorityStandbyOnly = true,
            },
            CleanMode.Aggressive => new CleanOptions
            {
                Mode = mode,
                Whitelist = list,
                ProtectForeground = protectForeground,
                MinWorkingSetBytes = 0,
                FlushFileCache = true,
                FlushModifiedList = true,
                PurgeStandby = true,
                CombineMemory = true,
            },
            _ => new CleanOptions
            {
                Mode = CleanMode.Balanced,
                Whitelist = list,
                ProtectForeground = protectForeground,
                MinWorkingSetBytes = 4L * 1024 * 1024,
                FlushFileCache = true,
                FlushModifiedList = true,
                PurgeStandby = true,
            },
        };
    }
}

/// <summary>Identificadores estáveis das operações (usados no JSON da CLI).</summary>
public static class OperationIds
{
    public const string WorkingSets = "workingSets";
    public const string FileCache = "fileCache";
    public const string ModifiedList = "modifiedList";
    public const string StandbyList = "standbyList";
    public const string StandbyLowPriority = "standbyLowPriority";
    public const string MemoryCombine = "memoryCombine";

    public static string DisplayName(string id) => id switch
    {
        WorkingSets => "Working sets",
        FileCache => "Cache de arquivos",
        ModifiedList => "Lista modificada",
        StandbyList => "Standby List",
        StandbyLowPriority => "Standby (baixa prioridade)",
        MemoryCombine => "Memory Combining",
        _ => id,
    };
}

public sealed record OperationResult(string Id, bool Success, string Detail)
{
    public static OperationResult Ok(string id, string detail) => new(id, true, detail);
    public static OperationResult Fail(string id, string detail) => new(id, false, detail);
}

/// <summary>Resultado completo de uma otimização.</summary>
public sealed class CleanResult
{
    public CleanMode Mode { get; init; }
    public DateTime StartedAtUtc { get; init; }
    public MemorySnapshot Before { get; init; } = new();
    public MemorySnapshot After { get; set; } = new();
    public TimeSpan Duration { get; set; }
    public bool IsElevated { get; init; }

    public int ProcessesTrimmed { get; set; }
    public int ProcessesProtected { get; set; }
    public int ProcessesFailed { get; set; }
    public int ProcessesSkippedSmall { get; set; }

    /// <summary>Soma da redução de working set dos processos compactados.</summary>
    public ulong WorkingSetReleasedBytes { get; set; }

    public List<OperationResult> Operations { get; } = new();
    public List<string> Warnings { get; } = new();

    /// <summary>Aumento de memória disponível (pode ser negativo se outro app alocou durante a limpeza).</summary>
    public long FreedBytes => (long)After.AvailableBytes - (long)Before.AvailableBytes;

    public bool AllSucceeded => Operations.All(o => o.Success);
}
