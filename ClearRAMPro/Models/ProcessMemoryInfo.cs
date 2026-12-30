using System.Collections.Generic;
using ClearRAMPro.Helpers;

namespace ClearRAMPro.Models;

/// <summary>Motivo de proteção. A ordem numérica define a precedência (maior vence).</summary>
public enum ProtectionReason
{
    None = 0,
    VisibleWindow = 1,
    Foreground = 2,
    Whitelist = 3,
    Critical = 4,
}

/// <summary>Consumo de memória de um aplicativo (processos agrupados pelo nome).</summary>
public sealed class ProcessMemoryInfo
{
    public string Name { get; init; } = string.Empty;
    public int InstanceCount { get; init; }
    public long WorkingSetBytes { get; init; }
    public long PrivateBytes { get; init; }
    public ProtectionReason Reason { get; init; }
    public bool IsWhitelisted { get; init; }

    /// <summary>Proporção (0–1) em relação ao maior consumidor — usada na barra visual.</summary>
    public double Fraction { get; init; }

    public bool IsProtected => Reason != ProtectionReason.None;
    public bool CanToggleWhitelist => Reason != ProtectionReason.Critical;

    public string WorkingSetText => ByteFormatter.Format(WorkingSetBytes);
    public string PrivateText => ByteFormatter.Format(PrivateBytes);
    public string InstancesText => InstanceCount > 1 ? $"{InstanceCount} processos" : "1 processo";
    public string Initial => Name.Length > 0 ? char.ToUpperInvariant(Name[0]).ToString() : "?";
    public string WhitelistActionText => IsWhitelisted ? "Desproteger" : "Proteger";

    public string StatusText => Reason switch
    {
        ProtectionReason.Critical => "Sistema",
        ProtectionReason.Whitelist => "Whitelist",
        ProtectionReason.Foreground => "Em foco",
        ProtectionReason.VisibleWindow => "Janela aberta",
        _ => "Otimizável",
    };
}

/// <summary>Resultado de uma varredura de processos.</summary>
public sealed record ProcessListSnapshot(IReadOnlyList<ProcessMemoryInfo> Items, int TotalProcesses, int ProtectedProcesses);
