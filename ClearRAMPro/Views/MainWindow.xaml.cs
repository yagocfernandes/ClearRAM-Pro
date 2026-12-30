using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using ClearRAMPro.ViewModels;

namespace ClearRAMPro.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
    }

    /// <summary>True quando o aplicativo está encerrando de fato (e não apenas recolhendo para a bandeja).</summary>
    public bool AllowClose { get; set; }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        if (WindowEffects.Apply(this))
        {
            // Mica ativo: torna o fundo transparente e os cartões translúcidos.
            Resources["WindowBackgroundBrush"] = Brushes.Transparent;

            var glassCard = new SolidColorBrush(Color.FromArgb(0xB8, 0x14, 0x18, 0x20));
            glassCard.Freeze();
            Resources["CardBrush"] = glassCard;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose && _viewModel.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    public void RestoreFromTray()
    {
        if (!IsVisible)
            Show();

        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
