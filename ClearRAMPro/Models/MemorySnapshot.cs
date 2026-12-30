using System;

namespace ClearRAMPro.Models;

/// <summary>Fotografia instantânea das métricas de memória física do sistema.</summary>
public sealed class MemorySnapshot
{
    public DateTime Timestamp { get; init; }

    /// <summary>RAM física total.</summary>
    public ulong TotalBytes { get; init; }

    /// <summary>Disponível = Standby + Free + Zero (o que o Windows pode entregar imediatamente).</summary>
    public ulong AvailableBytes { get; init; }

    /// <summary>Em uso = Total − Disponível.</summary>
    public ulong UsedBytes => TotalBytes > AvailableBytes ? TotalBytes - AvailableBytes : 0;

    /// <summary>Cache reaproveitável (Standby List). Sem admin, aproximado pelo SystemCache.</summary>
    public ulong StandbyBytes { get; init; }

    /// <summary>Páginas sujas aguardando gravação (Modified List). 0 se indisponível.</summary>
    public ulong ModifiedBytes { get; init; }

    /// <summary>Páginas Free + Zero. 0 se indisponível.</summary>
    public ulong FreeBytes { get; init; }

    public ulong SystemCacheBytes { get; init; }
    public ulong CommitTotalBytes { get; init; }
    public ulong CommitLimitBytes { get; init; }

    /// <summary>True quando as listas Standby/Modified/Free foram lidas diretamente do kernel (requer admin).</summary>
    public bool HasDetailedLists { get; init; }

    public uint ProcessCount { get; init; }
    public uint HandleCount { get; init; }
    public uint ThreadCount { get; init; }

    /// <summary>Percentual de RAM em uso (0–100).</summary>
    public double LoadPercent => TotalBytes == 0 ? 0 : UsedBytes * 100.0 / TotalBytes;

    public double CommitPercent => CommitLimitBytes == 0 ? 0 : CommitTotalBytes * 100.0 / CommitLimitBytes;
}
