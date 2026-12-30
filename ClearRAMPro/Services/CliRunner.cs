using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClearRAMPro.Core;
using ClearRAMPro.Helpers;
using ClearRAMPro.Models;

namespace ClearRAMPro.Services;

/// <summary>
/// Modo CLI / Headless para Power Automate Desktop, Agendador de Tarefas e scripts.
///
/// Códigos de saída (ExitCode):
///   0 = sucesso (inclui "skipped" quando o uso está abaixo de --threshold)
///   1 = concluído com avisos (alguma operação exigia admin ou falhou)
///   2 = argumentos inválidos
///   3 = erro fatal
/// </summary>
public static class CliRunner
{
    public const int ExitSuccess = 0;
    public const int ExitPartial = 1;
    public const int ExitInvalidArgs = 2;
    public const int ExitFatal = 3;

    /// <summary>Flags que pertencem à GUI e não ativam o modo CLI.</summary>
    private static readonly HashSet<string> GuiOnlyFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "--tray", "--minimized", "--restarted", "--gui",
    };

    public static bool IsCliInvocation(string[] args) =>
        args.Any(a => !string.IsNullOrWhiteSpace(a) && !GuiOnlyFlags.Contains(a.Trim()));

    public static int Run(string[] args)
    {
        CliOptions options;
        try
        {
            options = CliOptions.Parse(args, GuiOnlyFlags);
        }
        catch (CliParseException ex)
        {
            bool wantsJson = args.Any(a => a.Trim().TrimStart('-', '/').Equals("json", StringComparison.OrdinalIgnoreCase)
                                        || a.Trim().Equals("-j", StringComparison.OrdinalIgnoreCase));
            var output = new CliOutput(silent: false, json: wantsJson, pretty: false);
            output.Emit(new { success = false, exitCode = ExitInvalidArgs, action = "error", error = ex.Message },
                $"Erro: {ex.Message}{Environment.NewLine}Use --help para ver as opções.");
            return ExitInvalidArgs;
        }

        var cli = new CliOutput(options.Silent, options.Json, options.Pretty);

        try
        {
            switch (options.Command)
            {
                case CliCommand.Help:
                    cli.EmitText(HelpText, force: true);
                    return ExitSuccess;

                case CliCommand.Version:
                    cli.Emit(new { success = true, exitCode = ExitSuccess, action = "version", version = Version }, $"ClearRAM Pro {Version}");
                    return ExitSuccess;

                case CliCommand.Status:
                    return RunStatus(cli);

                case CliCommand.Top:
                    return RunTop(cli, options);

                default:
                    return RunClean(cli, options);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Erro fatal na CLI.", ex);
            cli.Emit(new { success = false, exitCode = ExitFatal, action = "error", error = ex.Message }, $"Erro fatal: {ex.Message}");
            return ExitFatal;
        }
    }

    // ═══════════════════════════════ Comandos ═══════════════════════════════

    private static int RunStatus(CliOutput cli)
    {
        var snapshot = new MemoryEngine().GetSnapshot();
        cli.Emit(new
        {
            success = true,
            exitCode = ExitSuccess,
            action = "status",
            elevated = PrivilegeManager.IsElevated,
            timestamp = DateTime.UtcNow,
            memory = ToDto(snapshot),
        }, $"ClearRAM Pro — Status da memória{Environment.NewLine}{DescribeSnapshot(snapshot)}");
        return ExitSuccess;
    }

    private static int RunTop(CliOutput cli, CliOptions options)
    {
        var config = ConfigService.Load(createIfMissing: false);
        var filter = new ProcessFilter(config.Whitelist.Concat(options.ExtraWhitelist), protectForeground: true, protectVisibleWindows: false);
        var list = new MemoryEngine().GetTopProcesses(options.TopCount, filter);

        var text = new StringBuilder($"ClearRAM Pro — Top {list.Items.Count} aplicativos por uso de RAM{Environment.NewLine}");
        foreach (var p in list.Items)
            text.AppendLine(CultureInfo.CurrentCulture, $"  {p.Name,-32} {p.WorkingSetText,10}  {p.InstancesText,-14} {(p.IsProtected ? "[" + p.StatusText + "]" : string.Empty)}");

        cli.Emit(new
        {
            success = true,
            exitCode = ExitSuccess,
            action = "top",
            timestamp = DateTime.UtcNow,
            totalProcesses = list.TotalProcesses,
            processes = list.Items.Select(p => new
            {
                name = p.Name,
                instances = p.InstanceCount,
                workingSetMB = ByteFormatter.ToMegabytes(p.WorkingSetBytes),
                privateMB = ByteFormatter.ToMegabytes(p.PrivateBytes),
                @protected = p.IsProtected,
                reason = p.IsProtected ? p.Reason.ToString() : null,
            }),
        }, text.ToString().TrimEnd());
        return ExitSuccess;
    }

    private static int RunClean(CliOutput cli, CliOptions options)
    {
        var config = ConfigService.Load(createIfMissing: false);
        var engine = new MemoryEngine();
        var mode = options.Mode ?? config.Mode;

        if (options.Threshold is double threshold)
        {
            var current = engine.GetSnapshot();
            if (current.LoadPercent < threshold)
            {
                string reason = string.Format(CultureInfo.InvariantCulture,
                    "Uso de memória ({0:0.0}%) abaixo do limite ({1:0}%).", current.LoadPercent, threshold);
                Logger.Info($"CLI clean ignorado: {reason}");
                cli.Emit(new
                {
                    success = true,
                    exitCode = ExitSuccess,
                    action = "skipped",
                    reason,
                    mode = mode.ToString().ToLowerInvariant(),
                    elevated = PrivilegeManager.IsElevated,
                    timestamp = DateTime.UtcNow,
                    memory = ToDto(current),
                }, $"ClearRAM Pro — Nada a fazer. {reason}");
                return ExitSuccess;
            }
        }

        var cleanOptions = CleanOptions.FromMode(mode,
            config.Whitelist.Concat(options.ExtraWhitelist),
            options.ProtectForeground ?? config.ProtectForegroundApp);

        var result = engine.Clean(cleanOptions);
        int exitCode = result.AllSucceeded ? ExitSuccess : ExitPartial;

        Logger.Info(string.Format(CultureInfo.InvariantCulture,
            "CLI clean mode={0} freed={1}MB before={2:0.0}% after={3:0.0}% trimmed={4} exit={5}",
            mode, ByteFormatter.ToMegabytes(Math.Max(0, result.FreedBytes)), result.Before.LoadPercent,
            result.After.LoadPercent, result.ProcessesTrimmed, exitCode));

        cli.Emit(new
        {
            success = true,
            exitCode,
            action = "clean",
            mode = mode.ToString().ToLowerInvariant(),
            elevated = result.IsElevated,
            timestamp = result.StartedAtUtc,
            durationMs = (long)result.Duration.TotalMilliseconds,
            freedMB = ByteFormatter.ToMegabytes(Math.Max(0, result.FreedBytes)),
            standbyFreedMB = ByteFormatter.ToMegabytes(Math.Max(0, (long)result.Before.StandbyBytes - (long)result.After.StandbyBytes)),
            workingSetReleasedMB = ByteFormatter.ToMegabytes(result.WorkingSetReleasedBytes),
            processes = new
            {
                trimmed = result.ProcessesTrimmed,
                @protected = result.ProcessesProtected,
                failed = result.ProcessesFailed,
                skippedSmall = result.ProcessesSkippedSmall,
            },
            before = ToDto(result.Before),
            after = ToDto(result.After),
            operations = result.Operations.Select(o => new { id = o.Id, success = o.Success, detail = o.Detail }),
            warnings = result.Warnings,
        }, DescribeResult(result));

        return exitCode;
    }

    // ═══════════════════════════════ Formatação ═══════════════════════════════

    private static object ToDto(MemorySnapshot s) => new
    {
        totalMB = ByteFormatter.ToMegabytes(s.TotalBytes),
        usedMB = ByteFormatter.ToMegabytes(s.UsedBytes),
        availableMB = ByteFormatter.ToMegabytes(s.AvailableBytes),
        loadPercent = Math.Round(s.LoadPercent, 1),
        standbyMB = ByteFormatter.ToMegabytes(s.StandbyBytes),
        modifiedMB = s.HasDetailedLists ? ByteFormatter.ToMegabytes(s.ModifiedBytes) : (long?)null,
        freeMB = s.HasDetailedLists ? ByteFormatter.ToMegabytes(s.FreeBytes) : (long?)null,
        commitMB = ByteFormatter.ToMegabytes(s.CommitTotalBytes),
        commitLimitMB = ByteFormatter.ToMegabytes(s.CommitLimitBytes),
        processCount = s.ProcessCount,
    };

    private static string DescribeSnapshot(MemorySnapshot s)
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.CurrentCulture, $"  Em uso     : {s.LoadPercent:0.0}% ({ByteFormatter.Format(s.UsedBytes)} de {ByteFormatter.Format(s.TotalBytes)})");
        sb.AppendLine(CultureInfo.CurrentCulture, $"  Disponível : {ByteFormatter.Format(s.AvailableBytes)}");
        sb.AppendLine(CultureInfo.CurrentCulture, $"  Standby    : {ByteFormatter.Format(s.StandbyBytes)}");
        if (s.HasDetailedLists)
            sb.AppendLine(CultureInfo.CurrentCulture, $"  Modificada : {ByteFormatter.Format(s.ModifiedBytes)}   Livre: {ByteFormatter.Format(s.FreeBytes)}");
        sb.Append(CultureInfo.CurrentCulture, $"  Commit     : {ByteFormatter.Format(s.CommitTotalBytes)} de {ByteFormatter.Format(s.CommitLimitBytes)}");
        return sb.ToString();
    }

    private static string DescribeResult(CleanResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"ClearRAM Pro — Otimização concluída (modo {CleanModeInfo.DisplayName(r.Mode)})");
        sb.AppendLine(CultureInfo.CurrentCulture, $"  Antes     : {r.Before.LoadPercent:0.0}% em uso ({ByteFormatter.Format(r.Before.UsedBytes)})");
        sb.AppendLine(CultureInfo.CurrentCulture, $"  Depois    : {r.After.LoadPercent:0.0}% em uso ({ByteFormatter.Format(r.After.UsedBytes)})");
        sb.AppendLine(CultureInfo.CurrentCulture, $"  Liberado  : {ByteFormatter.Format(Math.Max(0, r.FreedBytes))} em {r.Duration.TotalMilliseconds:0} ms");
        sb.AppendLine(CultureInfo.CurrentCulture, $"  Processos : {r.ProcessesTrimmed} compactados · {r.ProcessesProtected} protegidos · {r.ProcessesFailed} sem acesso");
        foreach (var op in r.Operations)
            sb.AppendLine($"  [{(op.Success ? "OK" : "!!")}] {OperationIds.DisplayName(op.Id)}: {op.Detail}");
        foreach (var w in r.Warnings)
            sb.AppendLine($"  Aviso: {w}");
        return sb.ToString().TrimEnd();
    }

    private static string Version =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    private const string HelpText = """
        ClearRAM Pro — Otimizador inteligente de memória RAM

        USO
          ClearRAM.exe [comando] [opções]

        COMANDOS
          --clean, -c           Otimiza a memória (padrão quando nenhum comando é informado)
          --status              Exibe métricas atuais de memória
          --top [N]             Lista os N aplicativos que mais consomem RAM (padrão 10)
          --version             Exibe a versão
          --help, -h, /?        Exibe esta ajuda

        OPÇÕES
          --mode <m>, -m <m>    safe | balanced | aggressive (padrão: o salvo no app)
          --threshold <N>       Só otimiza se o uso de RAM for >= N% (ex.: 80)
          --silent, -s          Nenhuma saída de texto (combine com --json para só o JSON)
          --json, -j            Saída em JSON (uma linha) para automação
          --pretty              JSON indentado
          --whitelist "a,b"     Protege processos adicionais nesta execução
          --no-foreground-protection
                                Não protege o app em primeiro plano

        CÓDIGOS DE SAÍDA
          0 sucesso (ou ignorado por --threshold)   1 concluído com avisos
          2 argumentos inválidos                      3 erro fatal

        EXEMPLOS
          ClearRAM.exe --clean --silent --json
          ClearRAM.exe --clean --mode aggressive --threshold 80 --json
          ClearRAM.exe --status --json --pretty

        Para liberar Standby List / cache de arquivos, execute elevado
        (Agendador de Tarefas: "Executar com privilégios mais altos").
        """;
}

// ═══════════════════════════════ Saída ═══════════════════════════════

/// <summary>Decide o que imprimir: JSON (se --json), texto (se não --silent) ou nada.</summary>
internal sealed class CliOutput
{
    private readonly bool _silent;
    private readonly bool _json;
    private readonly JsonSerializerOptions _jsonOptions;
    private bool _consoleReady;

    public CliOutput(bool silent, bool json, bool pretty)
    {
        _silent = silent;
        _json = json;
        _jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = pretty,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        };
    }

    public void Emit(object jsonPayload, string text)
    {
        if (_json)
            Write(JsonSerializer.Serialize(jsonPayload, _jsonOptions));
        else if (!_silent)
            Write(text);
    }

    public void EmitText(string text, bool force = false)
    {
        if (force || !_silent)
            Write(text);
    }

    private void Write(string text)
    {
        EnsureConsole();
        Console.Out.WriteLine(text);
        Console.Out.Flush();
    }

    /// <summary>
    /// Um WinExe não possui console. Se a saída padrão já estiver redirecionada (Power Automate
    /// "Executar comando DOS", pipes, arquivos), usa o handle herdado. Caso contrário, anexa ao
    /// console do processo pai (cmd/PowerShell) para que o texto apareça no terminal.
    /// </summary>
    private void EnsureConsole()
    {
        if (_consoleReady)
            return;
        _consoleReady = true;

        nint handle = Win32Native.GetStdHandle(Win32Native.STD_OUTPUT_HANDLE);
        if (handle == nint.Zero || handle == new nint(-1))
        {
            if (Win32Native.AttachConsole(Win32Native.ATTACH_PARENT_PROCESS))
                Console.Out.WriteLine();
        }

        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch
        {
            // ignora se o handle de saída não suportar troca de codepage
        }
    }
}

// ═══════════════════════════════ Parser ═══════════════════════════════

internal enum CliCommand { Clean, Status, Top, Help, Version }

internal sealed class CliParseException : Exception
{
    public CliParseException(string message) : base(message) { }
}

internal sealed class CliOptions
{
    public CliCommand Command { get; private set; } = CliCommand.Clean;
    public bool Silent { get; private set; }
    public bool Json { get; private set; }
    public bool Pretty { get; private set; }
    public CleanMode? Mode { get; private set; }
    public double? Threshold { get; private set; }
    public int TopCount { get; private set; } = 10;
    public bool? ProtectForeground { get; private set; }
    public List<string> ExtraWhitelist { get; } = new();

    private bool _commandSet;

    public static CliOptions Parse(string[] args, ISet<string> ignored)
    {
        var o = new CliOptions();

        for (int i = 0; i < args.Length; i++)
        {
            string raw = args[i].Trim();
            if (raw.Length == 0 || ignored.Contains(raw))
                continue;

            if (!LooksLikeFlag(raw))
                throw new CliParseException($"Argumento inesperado: '{raw}'.");

            // Aceita --chave=valor, --chave:valor, /chave:valor
            string key = raw.TrimStart('-', '/');
            string? inlineValue = null;
            int sep = key.IndexOfAny(new[] { '=', ':' });
            if (sep > 0)
            {
                inlineValue = key[(sep + 1)..];
                key = key[..sep];
            }

            key = key.ToLowerInvariant();

            string RequireValue()
            {
                if (inlineValue != null)
                    return inlineValue;
                if (i + 1 < args.Length && !LooksLikeFlag(args[i + 1].Trim()))
                    return args[++i].Trim();
                throw new CliParseException($"A opção '{raw}' requer um valor.");
            }

            switch (key)
            {
                case "clean": case "c": case "optimize": case "limpar":
                    o.SetCommand(CliCommand.Clean); break;

                case "status": case "info":
                    o.SetCommand(CliCommand.Status); break;

                case "top": case "list":
                    o.SetCommand(CliCommand.Top);
                    string? topValue = inlineValue;
                    if (topValue == null && i + 1 < args.Length && int.TryParse(args[i + 1].Trim(), out _))
                        topValue = args[++i].Trim();
                    if (topValue != null)
                    {
                        if (!int.TryParse(topValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1 || n > 500)
                            throw new CliParseException("--top deve ser um número entre 1 e 500.");
                        o.TopCount = n;
                    }
                    break;

                case "help": case "h": case "?":
                    o.SetCommand(CliCommand.Help); break;

                case "version": case "v":
                    o.SetCommand(CliCommand.Version); break;

                case "silent": case "s": case "quiet": case "q":
                    o.Silent = true; break;

                case "json": case "j":
                    o.Json = true; break;

                case "pretty":
                    o.Json = true; o.Pretty = true; break;

                case "mode": case "m":
                    string modeText = RequireValue();
                    if (!CleanModeInfo.TryParse(modeText, out var mode))
                        throw new CliParseException($"Modo inválido '{modeText}'. Use safe, balanced ou aggressive.");
                    o.Mode = mode;
                    break;

                case "safe": o.Mode = CleanMode.Safe; break;
                case "balanced": o.Mode = CleanMode.Balanced; break;
                case "aggressive": o.Mode = CleanMode.Aggressive; break;

                case "threshold": case "t": case "if-above":
                    string th = RequireValue().TrimEnd('%');
                    if (!double.TryParse(th, NumberStyles.Float, CultureInfo.InvariantCulture, out double t) || t < 1 || t > 99)
                        throw new CliParseException("--threshold deve ser um número entre 1 e 99.");
                    o.Threshold = t;
                    break;

                case "whitelist": case "protect": case "w":
                    foreach (string name in RequireValue().Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string normalized = ProcessFilter.NormalizeName(name);
                        if (normalized.Length > 0)
                            o.ExtraWhitelist.Add(normalized);
                    }
                    break;

                case "no-foreground-protection":
                    o.ProtectForeground = false; break;

                default:
                    throw new CliParseException($"Opção desconhecida: '{raw}'.");
            }
        }

        return o;
    }

    private void SetCommand(CliCommand command)
    {
        if (_commandSet && Command != command)
            throw new CliParseException("Informe apenas um comando por execução (--clean, --status, --top...).");
        Command = command;
        _commandSet = true;
    }

    private static bool LooksLikeFlag(string value) =>
        value.Length > 1 && (value[0] == '-' || value[0] == '/') && !char.IsDigit(value[1]);
}
