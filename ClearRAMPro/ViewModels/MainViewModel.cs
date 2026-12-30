using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using ClearRAMPro.Core;
using ClearRAMPro.Helpers;
using ClearRAMPro.Models;
using ClearRAMPro.Services;

namespace ClearRAMPro.ViewModels;

public enum AppPage { Dashboard, Processes, Settings }

public sealed class CleanCompletedEventArgs : EventArgs
{
    public CleanCompletedEventArgs(CleanResult result, bool automatic)
    {
        Result = result;
        Automatic = automatic;
    }

    public CleanResult Result { get; }
    public bool Automatic { get; }
}

/// <summary>
/// Estado reativo do dashboard: telemetria em tempo real, histórico, lista de processos,
/// auto-limpeza inteligente e configurações persistidas.
/// </summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private const int HistoryCapacity = 120;
    private const int SustainedTicksForAutoClean = 3;
    private const int TopProcessCount = 40;

    private readonly MemoryEngine _engine;
    private readonly AppConfig _config;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _saveTimer;
    private readonly Queue<double> _history = new();

    private long _tick;
    private int _ticksAboveThreshold;
    private bool _processRefreshRunning;
    private DateTime _lastAutoCleanUtc = DateTime.MinValue;
    private DateTime? _lastCleanLocal;
    private bool _disposed;

    public event EventHandler<CleanCompletedEventArgs>? CleanCompleted;
    public event EventHandler? RestartElevatedRequested;

    public MainViewModel(MemoryEngine engine, AppConfig config)
    {
        _engine = engine;
        _config = config;

        Whitelist = new ObservableCollection<string>(config.Whitelist);
        IsElevated = PrivilegeManager.IsElevated;

        _startWithWindows = StartupManager.IsEnabled();
        if (_startWithWindows != config.StartWithWindows)
        {
            config.StartWithWindows = _startWithWindows;
            ConfigService.Save(config);
        }

        _cleanStatusText = IsElevated
            ? "Pronto para otimizar."
            : "Modo limitado: execute como administrador para liberar Standby List e cache.";

        CleanCommand = new AsyncRelayCommand(() => CleanAsync(automatic: false), () => !IsCleaning);
        AddWhitelistCommand = new RelayCommand(_ => AddToWhitelist(NewWhitelistEntry), _ => !string.IsNullOrWhiteSpace(NewWhitelistEntry));
        RemoveWhitelistCommand = new RelayCommand(p => RemoveFromWhitelist(p as string));
        ToggleWhitelistCommand = new RelayCommand(p => ToggleWhitelist(p as string));
        RestartElevatedCommand = new RelayCommand(_ => RestartElevatedRequested?.Invoke(this, EventArgs.Empty), _ => !IsElevated);

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _saveTimer.Tick += (_, _) => FlushConfig();

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(config.RefreshIntervalMs),
        };
        _timer.Tick += OnTimerTick;

        RefreshSnapshot();
        _ = RefreshProcessesAsync();
        _timer.Start();
    }

    // ═══════════════════════════════ Comandos ═══════════════════════════════

    public ICommand CleanCommand { get; }
    public ICommand AddWhitelistCommand { get; }
    public ICommand RemoveWhitelistCommand { get; }
    public ICommand ToggleWhitelistCommand { get; }
    public ICommand RestartElevatedCommand { get; }

    // ═══════════════════════════════ Navegação ═══════════════════════════════

    private AppPage _currentPage = AppPage.Dashboard;
    public AppPage CurrentPage
    {
        get => _currentPage;
        set
        {
            if (SetProperty(ref _currentPage, value) && value == AppPage.Processes)
                _ = RefreshProcessesAsync();
        }
    }

    // ═══════════════════════════════ Telemetria ═══════════════════════════════

    public bool IsElevated { get; }

    private double _usagePercent;
    public double UsagePercent { get => _usagePercent; private set => SetProperty(ref _usagePercent, value); }

    private string _usageText = "0";
    public string UsageText { get => _usageText; private set => SetProperty(ref _usageText, value); }

    private string _usedText = "—";
    public string UsedText { get => _usedText; private set => SetProperty(ref _usedText, value); }

    private string _totalText = "—";
    public string TotalText { get => _totalText; private set => SetProperty(ref _totalText, value); }

    private string _usedOfTotalText = "—";
    public string UsedOfTotalText { get => _usedOfTotalText; private set => SetProperty(ref _usedOfTotalText, value); }

    private string _availableText = "—";
    public string AvailableText { get => _availableText; private set => SetProperty(ref _availableText, value); }

    private string _availableSubText = string.Empty;
    public string AvailableSubText { get => _availableSubText; private set => SetProperty(ref _availableSubText, value); }

    private string _standbyText = "—";
    public string StandbyText { get => _standbyText; private set => SetProperty(ref _standbyText, value); }

    private string _standbySubText = string.Empty;
    public string StandbySubText { get => _standbySubText; private set => SetProperty(ref _standbySubText, value); }

    private string _commitText = "—";
    public string CommitText { get => _commitText; private set => SetProperty(ref _commitText, value); }

    private string _commitSubText = string.Empty;
    public string CommitSubText { get => _commitSubText; private set => SetProperty(ref _commitSubText, value); }

    private string _healthLabel = string.Empty;
    public string HealthLabel { get => _healthLabel; private set => SetProperty(ref _healthLabel, value); }

    private double[] _historyValues = Array.Empty<double>();
    public double[] History { get => _historyValues; private set => SetProperty(ref _historyValues, value); }

    // ═══════════════════════════════ Processos ═══════════════════════════════

    private IReadOnlyList<ProcessMemoryInfo> _topProcesses = Array.Empty<ProcessMemoryInfo>();
    public IReadOnlyList<ProcessMemoryInfo> TopProcesses { get => _topProcesses; private set => SetProperty(ref _topProcesses, value); }

    private string _processSummaryText = "Analisando processos…";
    public string ProcessSummaryText { get => _processSummaryText; private set => SetProperty(ref _processSummaryText, value); }

    // ═══════════════════════════════ Limpeza ═══════════════════════════════

    private bool _isCleaning;
    public bool IsCleaning
    {
        get => _isCleaning;
        private set
        {
            if (SetProperty(ref _isCleaning, value))
                CommandManager.InvalidateRequerySuggested();
        }
    }

    private string _cleanStatusText;
    public string CleanStatusText { get => _cleanStatusText; private set => SetProperty(ref _cleanStatusText, value); }

    private bool _hasLastResult;
    public bool HasLastResult { get => _hasLastResult; private set => SetProperty(ref _hasLastResult, value); }

    private string _lastFreedText = "—";
    public string LastFreedText { get => _lastFreedText; private set => SetProperty(ref _lastFreedText, value); }

    private string _lastFreedLabel = "liberados";
    public string LastFreedLabel { get => _lastFreedLabel; private set => SetProperty(ref _lastFreedLabel, value); }

    private string _lastResultDetails = string.Empty;
    public string LastResultDetails { get => _lastResultDetails; private set => SetProperty(ref _lastResultDetails, value); }

    private string _lastResultMeta = string.Empty;
    public string LastResultMeta { get => _lastResultMeta; private set => SetProperty(ref _lastResultMeta, value); }

    private string? _lastWarningsText;
    public string? LastWarningsText { get => _lastWarningsText; private set => SetProperty(ref _lastWarningsText, value); }

    private string _lastCleanTimeText = string.Empty;
    public string LastCleanTimeText { get => _lastCleanTimeText; private set => SetProperty(ref _lastCleanTimeText, value); }

    public string AutoCleanStatusText => AutoCleanEnabled
        ? $"Auto-limpeza ativa acima de {AutoCleanThreshold}%"
        : "Auto-limpeza desativada";

    // ═══════════════════════════════ Configurações ═══════════════════════════════

    public CleanMode Mode
    {
        get => _config.Mode;
        set
        {
            if (_config.Mode == value) return;
            _config.Mode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ModeDescription));
            ScheduleSave();
            _ = RefreshProcessesAsync();
        }
    }

    public string ModeDescription => CleanModeInfo.Description(Mode);

    public bool AutoCleanEnabled
    {
        get => _config.AutoCleanEnabled;
        set
        {
            if (_config.AutoCleanEnabled == value) return;
            _config.AutoCleanEnabled = value;
            _ticksAboveThreshold = 0;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AutoCleanStatusText));
            ScheduleSave();
        }
    }

    public int AutoCleanThreshold
    {
        get => _config.AutoCleanThreshold;
        set
        {
            value = Math.Clamp(value, 50, 95);
            if (_config.AutoCleanThreshold == value) return;
            _config.AutoCleanThreshold = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AutoCleanStatusText));
            ScheduleSave();
        }
    }

    public int AutoCleanCooldownMinutes
    {
        get => _config.AutoCleanCooldownMinutes;
        set
        {
            value = Math.Clamp(value, 1, 120);
            if (_config.AutoCleanCooldownMinutes == value) return;
            _config.AutoCleanCooldownMinutes = value;
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    public bool ProtectForegroundApp
    {
        get => _config.ProtectForegroundApp;
        set
        {
            if (_config.ProtectForegroundApp == value) return;
            _config.ProtectForegroundApp = value;
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    private bool _startWithWindows;
    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            if (_startWithWindows == value) return;
            if (!StartupManager.SetEnabled(value, out string? error))
            {
                CleanStatusText = $"Não foi possível alterar a inicialização: {error}";
                OnPropertyChanged(); // reverte o toggle na UI
                return;
            }

            _startWithWindows = value;
            _config.StartWithWindows = value;
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    public bool StartMinimized
    {
        get => _config.StartMinimized;
        set
        {
            if (_config.StartMinimized == value) return;
            _config.StartMinimized = value;
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    public bool MinimizeToTray
    {
        get => _config.MinimizeToTray;
        set
        {
            if (_config.MinimizeToTray == value) return;
            _config.MinimizeToTray = value;
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    public bool ShowNotifications
    {
        get => _config.ShowNotifications;
        set
        {
            if (_config.ShowNotifications == value) return;
            _config.ShowNotifications = value;
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    public ObservableCollection<string> Whitelist { get; }

    private string _newWhitelistEntry = string.Empty;
    public string NewWhitelistEntry
    {
        get => _newWhitelistEntry;
        set
        {
            if (SetProperty(ref _newWhitelistEntry, value))
                CommandManager.InvalidateRequerySuggested();
        }
    }

    public string ConfigPath => ConfigService.ConfigPath;

    // ═══════════════════════════════ Loop de atualização ═══════════════════════════════

    private void OnTimerTick(object? sender, EventArgs e)
    {
        _tick++;
        RefreshSnapshot();

        int processInterval = CurrentPage == AppPage.Processes ? 3 : 10;
        if (_tick % processInterval == 0)
            _ = RefreshProcessesAsync();

        if (_tick % 5 == 0)
            UpdateLastCleanTimeText();

        EvaluateAutoClean();
    }

    private void RefreshSnapshot()
    {
        MemorySnapshot s;
        try
        {
            s = _engine.GetSnapshot();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Falha ao ler métricas: {ex.Message}");
            return;
        }

        double load = s.LoadPercent;
        UsagePercent = Math.Round(load, 1);
        UsageText = ((int)Math.Round(load)).ToString(CultureInfo.CurrentCulture);
        UsedText = ByteFormatter.Format(s.UsedBytes);
        TotalText = ByteFormatter.Format(s.TotalBytes);
        UsedOfTotalText = $"{UsedText} de {TotalText}";
        AvailableText = ByteFormatter.Format(s.AvailableBytes);
        AvailableSubText = s.HasDetailedLists ? $"{ByteFormatter.Format(s.FreeBytes)} totalmente livre" : "pronta para uso";
        StandbyText = ByteFormatter.Format(s.StandbyBytes);
        StandbySubText = s.HasDetailedLists ? $"{ByteFormatter.Format(s.ModifiedBytes)} modificada" : "cache do sistema";
        CommitText = ByteFormatter.Format(s.CommitTotalBytes);
        CommitSubText = $"limite {ByteFormatter.Format(s.CommitLimitBytes)}";
        HealthLabel = HealthPalette.GetLabel(load);

        _history.Enqueue(load);
        while (_history.Count > HistoryCapacity)
            _history.Dequeue();
        History = _history.ToArray();
    }

    private async Task RefreshProcessesAsync()
    {
        if (_processRefreshRunning || _disposed)
            return;
        _processRefreshRunning = true;

        try
        {
            string[] whitelist = Whitelist.ToArray();
            bool protectForeground = ProtectForegroundApp;
            bool protectVisible = Mode == CleanMode.Safe;

            var snapshot = await Task.Run(() =>
            {
                var filter = new ProcessFilter(whitelist, protectForeground, protectVisible);
                return _engine.GetTopProcesses(TopProcessCount, filter);
            });

            TopProcesses = snapshot.Items;
            ProcessSummaryText = $"{snapshot.TotalProcesses} processos em execução · {snapshot.ProtectedProcesses} protegidos";
        }
        catch (Exception ex)
        {
            Logger.Warn($"Falha ao listar processos: {ex.Message}");
        }
        finally
        {
            _processRefreshRunning = false;
        }
    }

    private void EvaluateAutoClean()
    {
        if (!AutoCleanEnabled || IsCleaning)
        {
            _ticksAboveThreshold = 0;
            return;
        }

        // Exige uso alto sustentado (evita reagir a picos momentâneos).
        _ticksAboveThreshold = UsagePercent >= AutoCleanThreshold ? _ticksAboveThreshold + 1 : 0;
        if (_ticksAboveThreshold < SustainedTicksForAutoClean)
            return;

        if (DateTime.UtcNow - _lastAutoCleanUtc < _config.AutoCleanCooldown)
            return;

        _lastAutoCleanUtc = DateTime.UtcNow;
        _ticksAboveThreshold = 0;
        _ = CleanAsync(automatic: true);
    }

    // ═══════════════════════════════ Limpeza ═══════════════════════════════

    private async Task CleanAsync(bool automatic)
    {
        if (IsCleaning)
            return;

        IsCleaning = true;
        CleanStatusText = "Preparando…";

        try
        {
            var options = CleanOptions.FromMode(Mode, Whitelist.ToArray(), ProtectForegroundApp);
            var progress = new Progress<string>(message => CleanStatusText = message);

            var result = await Task.Run(() => _engine.Clean(options, progress));

            ApplyResult(result, automatic);
            Logger.Info($"Otimização {(automatic ? "automática" : "manual")} modo={result.Mode} liberado={ByteFormatter.ToMegabytes(Math.Max(0, result.FreedBytes))}MB compactados={result.ProcessesTrimmed}");
            CleanCompleted?.Invoke(this, new CleanCompletedEventArgs(result, automatic));
        }
        catch (Exception ex)
        {
            Logger.Error("Falha na otimização.", ex);
            CleanStatusText = $"Falha: {ex.Message}";
        }
        finally
        {
            IsCleaning = false;
            RefreshSnapshot();
            _ = RefreshProcessesAsync();
        }
    }

    private void ApplyResult(CleanResult result, bool automatic)
    {
        long freed = Math.Max(0, result.FreedBytes);
        _lastCleanLocal = DateTime.Now;

        HasLastResult = true;
        if (freed > 0)
        {
            LastFreedText = ByteFormatter.Format(freed);
            LastFreedLabel = "liberados";
            CleanStatusText = $"Pronto! {LastFreedText} liberados.";
        }
        else if (result.WorkingSetReleasedBytes > 0)
        {
            LastFreedText = ByteFormatter.Format(result.WorkingSetReleasedBytes);
            LastFreedLabel = "compactados";
            CleanStatusText = $"Pronto! {LastFreedText} compactados de processos.";
        }
        else
        {
            LastFreedText = "0 B";
            LastFreedLabel = "liberados";
            CleanStatusText = "Pronto! A memória já estava otimizada.";
        }

        LastResultDetails = $"{result.ProcessesTrimmed} processos compactados · {result.ProcessesProtected} protegidos · " +
                            $"working sets −{ByteFormatter.Format(result.WorkingSetReleasedBytes)}";
        LastResultMeta = $"Modo {CleanModeInfo.DisplayName(result.Mode)}{(automatic ? " · automática" : string.Empty)} · " +
                         $"{result.Duration.TotalMilliseconds:0} ms · {result.Before.LoadPercent:0}% → {result.After.LoadPercent:0}%";
        LastWarningsText = result.Warnings.Count > 0 ? string.Join(Environment.NewLine, result.Warnings) : null;

        UpdateLastCleanTimeText();
    }

    private void UpdateLastCleanTimeText()
    {
        if (_lastCleanLocal is not DateTime when)
            return;

        var elapsed = DateTime.Now - when;
        LastCleanTimeText = elapsed.TotalSeconds < 60 ? "agora mesmo"
            : elapsed.TotalMinutes < 60 ? $"há {(int)elapsed.TotalMinutes} min"
            : $"às {when:HH:mm}";
    }

    // ═══════════════════════════════ Whitelist ═══════════════════════════════

    private void AddToWhitelist(string? name)
    {
        string normalized = ProcessFilter.NormalizeName(name);
        if (normalized.Length == 0)
            return;

        if (!Whitelist.Any(w => string.Equals(w, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            int index = 0;
            while (index < Whitelist.Count && string.Compare(Whitelist[index], normalized, StringComparison.OrdinalIgnoreCase) < 0)
                index++;
            Whitelist.Insert(index, normalized);
            OnWhitelistChanged();
        }

        NewWhitelistEntry = string.Empty;
    }

    private void RemoveFromWhitelist(string? name)
    {
        var existing = Whitelist.FirstOrDefault(w => string.Equals(w, name, StringComparison.OrdinalIgnoreCase));
        if (existing == null)
            return;
        Whitelist.Remove(existing);
        OnWhitelistChanged();
    }

    private void ToggleWhitelist(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;

        if (Whitelist.Any(w => string.Equals(w, name, StringComparison.OrdinalIgnoreCase)))
            RemoveFromWhitelist(name);
        else
            AddToWhitelist(name);
    }

    private void OnWhitelistChanged()
    {
        ScheduleSave();
        _ = RefreshProcessesAsync();
    }

    // ═══════════════════════════════ Persistência ═══════════════════════════════

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void FlushConfig()
    {
        _saveTimer.Stop();
        try
        {
            _config.Whitelist = Whitelist.ToList();
            ConfigService.Save(_config);
        }
        catch (Exception ex)
        {
            Logger.Error("Falha ao salvar configurações.", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Stop();
        FlushConfig();
    }
}
