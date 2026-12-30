using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using ClearRAMPro.Models;

namespace ClearRAMPro.Core;

/// <summary>
/// Motor de memória: leitura de métricas e limpeza segura.
///
/// Pipeline de otimização (nenhum processo é encerrado):
///   1. Trim de working sets (EmptyWorkingSet) — por processo, respeitando o <see cref="ProcessFilter"/>.
///      As páginas saem do working set e vão para as listas Standby/Modified; se o app
///      precisar delas, voltam via soft fault (sem acesso a disco).
///   2. Flush do cache de arquivos do sistema (SetSystemFileCacheSize -1/-1).
///   3. Flush da Modified Page List (grava páginas sujas no pagefile → viram Standby).
///   4. Purge da Standby List (total ou só prioridade baixa) → páginas viram Free/Zero.
///   5. (Agressivo) Memory Combining: deduplicação de páginas idênticas (Win10+).
/// </summary>
public sealed class MemoryEngine
{
    private static readonly SemaphoreSlim CleanLock = new(1, 1);
    private bool _memoryListsUnavailable;

    public MemoryEngine()
    {
        // Privilégio necessário para consultar as listas de memória (Standby/Modified) em detalhe.
        if (PrivilegeManager.IsElevated)
            PrivilegeManager.EnablePrivilege(Win32Native.SE_PROF_SINGLE_PROCESS_NAME);
    }

    public bool IsCleaning => CleanLock.CurrentCount == 0;

    // ═══════════════════════════════ Leitura ═══════════════════════════════

    public MemorySnapshot GetSnapshot()
    {
        var status = new Win32Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Win32Native.MEMORYSTATUSEX>() };
        if (!Win32Native.GlobalMemoryStatusEx(ref status))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        ulong pageSize = 4096, commitTotal = 0, commitLimit = 0, systemCache = 0;
        uint processCount = 0, handleCount = 0, threadCount = 0;

        if (Win32Native.GetPerformanceInfo(out var perf, (uint)Marshal.SizeOf<Win32Native.PERFORMANCE_INFORMATION>()))
        {
            pageSize = perf.PageSize == 0 ? 4096 : (ulong)perf.PageSize;
            commitTotal = (ulong)perf.CommitTotal * pageSize;
            commitLimit = (ulong)perf.CommitLimit * pageSize;
            systemCache = (ulong)perf.SystemCache * pageSize;
            processCount = perf.ProcessCount;
            handleCount = perf.HandleCount;
            threadCount = perf.ThreadCount;
        }

        bool detailed = TryQueryMemoryLists(pageSize, out ulong standby, out ulong modified, out ulong free);

        return new MemorySnapshot
        {
            Timestamp = DateTime.UtcNow,
            TotalBytes = status.ullTotalPhys,
            AvailableBytes = status.ullAvailPhys,
            StandbyBytes = detailed ? standby : systemCache,
            ModifiedBytes = detailed ? modified : 0,
            FreeBytes = detailed ? free : 0,
            SystemCacheBytes = systemCache,
            CommitTotalBytes = commitTotal,
            CommitLimitBytes = commitLimit,
            HasDetailedLists = detailed,
            ProcessCount = processCount,
            HandleCount = handleCount,
            ThreadCount = threadCount,
        };
    }

    /// <summary>
    /// Lê SYSTEM_MEMORY_LIST_INFORMATION via buffer bruto (independe de arquitetura):
    /// ZeroPageCount, FreePageCount, ModifiedPageCount, ModifiedNoWritePageCount, BadPageCount,
    /// PageCountByPriority[8], RepurposedPagesByPriority[8], ModifiedPageCountPageFile.
    /// </summary>
    private bool TryQueryMemoryLists(ulong pageSize, out ulong standby, out ulong modified, out ulong free)
    {
        standby = modified = free = 0;
        if (_memoryListsUnavailable)
            return false;

        int ptr = nint.Size;
        int length = ptr * 22;
        nint buffer = Marshal.AllocHGlobal(length);
        try
        {
            int status = Win32Native.NtQuerySystemInformation(Win32Native.SystemMemoryListInformation, buffer, length, out _);
            if (status != Win32Native.STATUS_SUCCESS)
            {
                if (status is Win32Native.STATUS_PRIVILEGE_NOT_HELD or Win32Native.STATUS_ACCESS_DENIED or Win32Native.STATUS_INVALID_INFO_CLASS)
                    _memoryListsUnavailable = true;
                return false;
            }

            ulong Read(int index) => unchecked((ulong)Marshal.ReadIntPtr(buffer, index * ptr).ToInt64());

            free = (Read(0) + Read(1)) * pageSize;          // Zero + Free
            modified = Read(2) * pageSize;                  // Modified
            ulong standbyPages = 0;
            for (int i = 5; i < 13; i++)                    // PageCountByPriority[0..7]
                standbyPages += Read(i);
            standby = standbyPages * pageSize;
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Lista os processos (agrupados por nome) que mais consomem RAM.</summary>
    public ProcessListSnapshot GetTopProcesses(int count, ProcessFilter filter)
    {
        var groups = new Dictionary<string, Aggregate>(StringComparer.OrdinalIgnoreCase);
        int total = 0, protectedCount = 0;

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                string name;
                int pid;
                long ws, priv;
                try
                {
                    name = process.ProcessName;
                    pid = process.Id;
                    ws = process.WorkingSet64;
                    priv = process.PrivateMemorySize64;
                }
                catch
                {
                    continue;
                }

                total++;
                var decision = filter.Evaluate(pid, name);
                if (decision.IsProtected)
                    protectedCount++;

                if (!groups.TryGetValue(name, out var agg))
                {
                    agg = new Aggregate { Name = name };
                    groups[name] = agg;
                }

                agg.Count++;
                agg.WorkingSet += ws;
                agg.Private += priv;
                if (decision.Reason > agg.Reason)
                    agg.Reason = decision.Reason;
            }
        }

        var top = groups.Values.OrderByDescending(g => g.WorkingSet).Take(Math.Max(1, count)).ToList();
        long max = top.Count > 0 ? Math.Max(1, top[0].WorkingSet) : 1;

        var items = top.Select(g => new ProcessMemoryInfo
        {
            Name = g.Name,
            InstanceCount = g.Count,
            WorkingSetBytes = g.WorkingSet,
            PrivateBytes = g.Private,
            Reason = g.Reason,
            IsWhitelisted = filter.IsWhitelisted(g.Name),
            Fraction = (double)g.WorkingSet / max,
        }).ToList();

        return new ProcessListSnapshot(items, total, protectedCount);
    }

    private sealed class Aggregate
    {
        public string Name = string.Empty;
        public int Count;
        public long WorkingSet;
        public long Private;
        public ProtectionReason Reason;
    }

    // ═══════════════════════════════ Limpeza ═══════════════════════════════

    /// <summary>
    /// Executa a otimização conforme <paramref name="options"/>. Thread-safe: apenas uma
    /// limpeza por vez (lança <see cref="InvalidOperationException"/> se já houver uma em andamento).
    /// </summary>
    public CleanResult Clean(CleanOptions options, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!CleanLock.Wait(0))
            throw new InvalidOperationException("Uma otimização já está em andamento.");

        try
        {
            var stopwatch = Stopwatch.StartNew();
            var before = GetSnapshot();
            var result = new CleanResult
            {
                Mode = options.Mode,
                Before = before,
                IsElevated = PrivilegeManager.IsElevated,
                StartedAtUtc = DateTime.UtcNow,
            };

            var privileges = PrivilegeManager.EnableOptimizationPrivileges();
            bool hasQuota = privileges[Win32Native.SE_INCREASE_QUOTA_NAME];
            bool hasProfile = privileges[Win32Native.SE_PROF_SINGLE_PROCESS_NAME];

            if (!result.IsElevated)
                result.Warnings.Add("Executando sem privilégios de administrador: apenas processos do usuário atual foram compactados e as listas de sistema não foram limpas.");

            // 1 ── Working sets
            if (options.TrimWorkingSets)
            {
                progress?.Report("Compactando working sets…");
                result.Operations.Add(TrimWorkingSets(options, result, cancellationToken));
            }

            // 2 ── Cache de arquivos do sistema
            if (options.FlushFileCache)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report("Esvaziando cache de arquivos…");
                result.Operations.Add(hasQuota
                    ? FlushFileCache()
                    : OperationResult.Fail(OperationIds.FileCache, "Requer privilégios de administrador"));
            }

            // 3 ── Modified Page List
            if (options.FlushModifiedList)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report("Gravando lista modificada…");
                var modResult = hasProfile
                    ? RunMemoryListCommand(OperationIds.ModifiedList, Win32Native.MemoryListCommand.MemoryFlushModifiedList)
                    : OperationResult.Fail(OperationIds.ModifiedList, "Requer privilégios de administrador");
                result.Operations.Add(modResult);

                // Dá um breve intervalo para o Modified Page Writer mover páginas para Standby antes do purge.
                if (modResult.Success && options.PurgeStandby)
                    Thread.Sleep(120);
            }

            // 4 ── Standby List
            if (options.PurgeStandby)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report("Liberando Standby List…");
                string id = options.LowPriorityStandbyOnly ? OperationIds.StandbyLowPriority : OperationIds.StandbyList;
                var command = options.LowPriorityStandbyOnly
                    ? Win32Native.MemoryListCommand.MemoryPurgeLowPriorityStandbyList
                    : Win32Native.MemoryListCommand.MemoryPurgeStandbyList;
                result.Operations.Add(hasProfile
                    ? RunMemoryListCommand(id, command)
                    : OperationResult.Fail(id, "Requer privilégios de administrador"));
            }

            // 5 ── Memory Combining
            if (options.CombineMemory)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report("Combinando páginas idênticas…");
                result.Operations.Add(hasProfile
                    ? CombineMemory(before.TotalBytes)
                    : OperationResult.Fail(OperationIds.MemoryCombine, "Requer privilégios de administrador"));
            }

            progress?.Report("Medindo resultado…");
            Thread.Sleep(250); // deixa os contadores do kernel se estabilizarem
            result.After = GetSnapshot();
            result.Duration = stopwatch.Elapsed;

            foreach (var failed in result.Operations.Where(o => !o.Success && o.Id != OperationIds.WorkingSets))
            {
                // Sem elevação, o aviso geral acima já explica por que as operações de sistema foram puladas.
                if (!result.IsElevated && failed.Detail.Contains("administrador", StringComparison.OrdinalIgnoreCase))
                    continue;

                string message = $"{OperationIds.DisplayName(failed.Id)}: {failed.Detail}";
                if (!result.Warnings.Contains(message))
                    result.Warnings.Add(message);
            }

            return result;
        }
        finally
        {
            CleanLock.Release();
        }
    }

    private static OperationResult TrimWorkingSets(CleanOptions options, CleanResult result, CancellationToken ct)
    {
        var filter = new ProcessFilter(options.Whitelist, options.ProtectForeground, options.ProtectVisibleWindows);
        uint countersSize = (uint)Marshal.SizeOf<Win32Native.PROCESS_MEMORY_COUNTERS>();
        int trimmed = 0, protectedCount = 0, failed = 0, small = 0;
        ulong released = 0;

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                ct.ThrowIfCancellationRequested();

                string name;
                int pid;
                long workingSet;
                try
                {
                    name = process.ProcessName;
                    pid = process.Id;
                    workingSet = process.WorkingSet64;
                }
                catch
                {
                    continue;
                }

                if (filter.Evaluate(pid, name).IsProtected)
                {
                    protectedCount++;
                    continue;
                }

                if (workingSet < options.MinWorkingSetBytes)
                {
                    small++;
                    continue;
                }

                nint handle = Win32Native.OpenProcess(
                    Win32Native.PROCESS_QUERY_LIMITED_INFORMATION | Win32Native.PROCESS_SET_QUOTA, false, pid);
                if (handle == nint.Zero)
                {
                    failed++;
                    continue;
                }

                try
                {
                    bool hasBefore = Win32Native.GetProcessMemoryInfo(handle, out var pre, countersSize);
                    if (Win32Native.EmptyWorkingSet(handle))
                    {
                        trimmed++;
                        if (hasBefore && Win32Native.GetProcessMemoryInfo(handle, out var post, countersSize)
                                      && pre.WorkingSetSize > post.WorkingSetSize)
                        {
                            released += (ulong)(pre.WorkingSetSize - post.WorkingSetSize);
                        }
                    }
                    else
                    {
                        failed++;
                    }
                }
                finally
                {
                    Win32Native.CloseHandle(handle);
                }
            }
        }

        result.ProcessesTrimmed = trimmed;
        result.ProcessesProtected = protectedCount;
        result.ProcessesFailed = failed;
        result.ProcessesSkippedSmall = small;
        result.WorkingSetReleasedBytes = released;

        string detail = $"{trimmed} compactados, {protectedCount} protegidos, {failed} sem acesso";
        return trimmed > 0 || failed == 0
            ? OperationResult.Ok(OperationIds.WorkingSets, detail)
            : OperationResult.Fail(OperationIds.WorkingSets, detail);
    }

    private static OperationResult FlushFileCache()
    {
        // (SIZE_T)-1 em ambos os limites = esvaziar o working set do cache de arquivos.
        if (Win32Native.SetSystemFileCacheSize(nuint.MaxValue, nuint.MaxValue, 0))
            return OperationResult.Ok(OperationIds.FileCache, "Cache de arquivos esvaziado");

        int error = Marshal.GetLastWin32Error();
        return OperationResult.Fail(OperationIds.FileCache, error == Win32Native.ERROR_PRIVILEGE_NOT_HELD
            ? "Requer privilégios de administrador"
            : new Win32Exception(error).Message);
    }

    private static OperationResult RunMemoryListCommand(string id, Win32Native.MemoryListCommand command)
    {
        int value = (int)command;
        int status = Win32Native.NtSetSystemInformation(Win32Native.SystemMemoryListInformation, ref value, sizeof(int));
        return status == Win32Native.STATUS_SUCCESS
            ? OperationResult.Ok(id, "Concluído")
            : OperationResult.Fail(id, Win32Native.DescribeNtStatus(status));
    }

    private static OperationResult CombineMemory(ulong totalBytes)
    {
        var info = new Win32Native.MEMORY_COMBINE_INFORMATION_EX();
        int status = Win32Native.NtSetSystemInformationCombine(
            Win32Native.SystemCombinePhysicalMemoryInformation, ref info, Marshal.SizeOf<Win32Native.MEMORY_COMBINE_INFORMATION_EX>());

        if (status != Win32Native.STATUS_SUCCESS)
            return OperationResult.Fail(OperationIds.MemoryCombine, Win32Native.DescribeNtStatus(status));

        ulong pages = (ulong)info.PagesCombined;
        return OperationResult.Ok(OperationIds.MemoryCombine, $"{pages:N0} páginas combinadas");
    }
}
