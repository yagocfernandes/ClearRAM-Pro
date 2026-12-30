using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ClearRAMPro.Core;
using ClearRAMPro.Helpers;
using ClearRAMPro.Services;
using ClearRAMPro.ViewModels;
using ClearRAMPro.Views;

namespace ClearRAMPro;

/// <summary>
/// Roteador de inicialização:
///  • Argumentos CLI (--clean, --status, --top, --help...) → executa em modo headless e encerra com ExitCode.
///  • Sem argumentos (ou --tray / --minimized / --restarted) → inicia a GUI com instância única e System Tray.
/// </summary>
public partial class App : Application
{
    private const string SingleInstanceMutexName = "Local\\ClearRAMPro_SingleInstance_Mutex";
    private const string ShowWindowEventName = "Local\\ClearRAMPro_ShowWindow_Event";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private CancellationTokenSource? _ipcCts;

    private MainViewModel? _viewModel;
    private MainWindow? _mainWindow;
    private TrayService? _trayService;
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        RegisterExceptionHandlers();

        // 1. Modo CLI / Silent (headless — nenhuma janela é criada)
        if (CliRunner.IsCliInvocation(e.Args))
        {
            int exitCode = CliRunner.Run(e.Args);
            Environment.Exit(exitCode);
            return;
        }

        // 2. Modo GUI — garante instância única por sessão do usuário
        bool isRestarted = HasFlag(e.Args, "--restarted");
        if (!AcquireSingleInstance(isRestarted))
        {
            SignalExistingInstance();
            Shutdown(0);
            return;
        }

        base.OnStartup(e);

        try
        {
            var config = ConfigService.Load();
            var engine = new MemoryEngine();
            _viewModel = new MainViewModel(engine, config);
            _mainWindow = new MainWindow(_viewModel);
            _trayService = new TrayService(_viewModel, ShowMainWindow, ExitApplication);

            _viewModel.CleanCompleted += OnCleanCompleted;
            _viewModel.RestartElevatedRequested += OnRestartElevatedRequested;
            _mainWindow.Closed += (_, _) =>
            {
                if (!_exiting)
                    ExitApplication();
            };

            StartActivationListener();

            bool startInTray = HasFlag(e.Args, "--minimized") ||
                               (HasFlag(e.Args, "--tray") && config.StartMinimized);

            if (!startInTray)
                _mainWindow.Show();

            Logger.Info($"ClearRAM Pro iniciado (elevado={PrivilegeManager.IsElevated}, tray={startInTray}).");
        }
        catch (Exception ex)
        {
            Logger.Error("Falha ao inicializar a interface.", ex);
            MessageBox.Show($"Não foi possível iniciar o ClearRAM Pro:\n\n{ex.Message}",
                "ClearRAM Pro", MessageBoxButton.OK, MessageBoxImage.Error);
            ExitApplication();
        }
    }

    private void OnCleanCompleted(object? sender, CleanCompletedEventArgs e)
    {
        if (_viewModel == null || _trayService == null || !_viewModel.ShowNotifications)
            return;

        // Mostra notificação na bandeja quando a janela está oculta ou quando foi auto-limpeza.
        bool windowVisible = _mainWindow is { IsVisible: true, WindowState: not WindowState.Minimized };
        if (windowVisible && !e.Automatic)
            return;

        long freed = Math.Max(0, e.Result.FreedBytes);
        string title = e.Automatic ? "Auto-limpeza concluída" : "Otimização concluída";
        string body = freed > 0
            ? $"{ByteFormatter.Format(freed)} liberados · RAM agora em {e.Result.After.LoadPercent:0}%."
            : $"Memória verificada · RAM em {e.Result.After.LoadPercent:0}%.";

        _trayService.ShowNotification(title, body);
    }

    private void OnRestartElevatedRequested(object? sender, EventArgs e)
    {
        _viewModel?.FlushConfig();

        if (PrivilegeManager.RestartElevated("--restarted"))
            ExitApplication();
    }

    private void ShowMainWindow()
    {
        if (_mainWindow == null)
            return;

        if (Dispatcher.CheckAccess())
            _mainWindow.RestoreFromTray();
        else
            Dispatcher.BeginInvoke(() => _mainWindow?.RestoreFromTray());
    }

    private void ExitApplication()
    {
        if (_exiting)
            return;
        _exiting = true;

        _ipcCts?.Cancel();

        if (_viewModel != null)
        {
            _viewModel.CleanCompleted -= OnCleanCompleted;
            _viewModel.RestartElevatedRequested -= OnRestartElevatedRequested;
            _viewModel.Dispose();
        }

        _trayService?.Dispose();

        if (_mainWindow != null)
        {
            _mainWindow.AllowClose = true;
            _mainWindow.Close();
        }

        ReleaseSingleInstance();
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ReleaseSingleInstance();
        base.OnExit(e);
    }

    // ═══════════════════════════════ Instância única ═══════════════════════════════

    private bool AcquireSingleInstance(bool waitForPrevious)
    {
        _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (createdNew)
            return true;

        if (waitForPrevious)
        {
            try
            {
                if (_instanceMutex.WaitOne(TimeSpan.FromSeconds(5)))
                    return true;
            }
            catch (AbandonedMutexException)
            {
                return true;
            }
        }

        _instanceMutex.Dispose();
        _instanceMutex = null;
        return false;
    }

    private void StartActivationListener()
    {
        try
        {
            _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
            _ipcCts = new CancellationTokenSource();
            var ct = _ipcCts.Token;

            Task.Run(() =>
            {
                var handles = new WaitHandle[] { _showWindowEvent, ct.WaitHandle };
                while (!ct.IsCancellationRequested)
                {
                    if (WaitHandle.WaitAny(handles) == 0)
                        ShowMainWindow();
                }
            }, ct);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Não foi possível iniciar o listener de instância única: {ex.Message}");
        }
    }

    private static void SignalExistingInstance()
    {
        try
        {
            using var existing = EventWaitHandle.OpenExisting(ShowWindowEventName);
            existing.Set();
        }
        catch
        {
            // Se a instância anterior está elevada e esta não, o Windows pode bloquear OpenExisting.
        }
    }

    private void ReleaseSingleInstance()
    {
        try
        {
            _ipcCts?.Cancel();
            _ipcCts?.Dispose();
            _ipcCts = null;

            _showWindowEvent?.Dispose();
            _showWindowEvent = null;

            if (_instanceMutex != null)
            {
                try { _instanceMutex.ReleaseMutex(); } catch { }
                _instanceMutex.Dispose();
                _instanceMutex = null;
            }
        }
        catch
        {
            // ignora erros na finalização
        }
    }

    // ═══════════════════════════════ Exceções globais ═══════════════════════════════

    private void RegisterExceptionHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            Logger.Error("Exceção não tratada na UI.", args.Exception);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                Logger.Error("Exceção fatal no AppDomain.", ex);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Logger.Error("Exceção não observada em Task.", args.Exception);
            args.SetObserved();
        };
    }

    private static bool HasFlag(string[] args, string flag) =>
        args.Any(a => string.Equals(a.Trim(), flag, StringComparison.OrdinalIgnoreCase));
}
