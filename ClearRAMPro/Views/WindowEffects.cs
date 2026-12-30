using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using ClearRAMPro.Core;

namespace ClearRAMPro.Views;

/// <summary>
/// Efeitos nativos de janela via DWM: modo escuro na moldura, cantos arredondados (Win11)
/// e material Mica (Win11 22H2+). Em sistemas sem suporte, mantém fundo sólido escuro.
/// </summary>
public static class WindowEffects
{
    private const int Windows11_22H2 = 22621;

    /// <returns>True se o Mica foi aplicado (o fundo WPF deve ficar translúcido).</returns>
    public static bool Apply(Window window)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == nint.Zero)
            return false;

        try
        {
            int dark = 1;
            Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            int corner = Win32Native.DWMWCP_ROUND;
            Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            if (Environment.OSVersion.Version.Build < Windows11_22H2)
                return false;

            int backdrop = Win32Native.DWMSBT_MAINWINDOW;
            if (Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int)) != 0)
                return false;

            // O conteúdo WPF precisa ser transparente para o Mica aparecer por trás.
            var source = HwndSource.FromHwnd(hwnd);
            if (source?.CompositionTarget != null)
                source.CompositionTarget.BackgroundColor = Colors.Transparent;

            var chrome = WindowChrome.GetWindowChrome(window);
            if (chrome != null)
                chrome.GlassFrameThickness = new Thickness(-1);

            var margins = new Win32Native.MARGINS(-1);
            Win32Native.DwmExtendFrameIntoClientArea(hwnd, ref margins);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
