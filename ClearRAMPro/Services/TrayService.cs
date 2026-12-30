using System;
using System.ComponentModel;
using ClearRAMPro.Core;
using ClearRAMPro.Helpers;
using ClearRAMPro.ViewModels;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using WinForms = System.Windows.Forms;

namespace ClearRAMPro.Services;

/// <summary>
/// Ícone na bandeja do sistema com percentual de RAM em tempo real (cor dinâmica),
/// menu de contexto escuro e notificações.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly WinForms.ToolStripMenuItem _statusItem;
    private readonly WinForms.ToolStripMenuItem _cleanItem;
    private readonly WinForms.ToolStripMenuItem _autoCleanItem;
    private readonly MainViewModel _viewModel;

    private Drawing.Icon? _currentIcon;
    private nint _currentIconHandle;
    private int _lastRenderedPercent = -1;
    private bool _disposed;

    public TrayService(MainViewModel viewModel, Action showWindow, Action exitApplication)
    {
        _viewModel = viewModel;

        var font = new Drawing.Font("Segoe UI", 9.5f);
        _menu = new WinForms.ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(),
            Font = font,
            ShowImageMargin = false,
            ShowCheckMargin = true,
            Padding = new WinForms.Padding(2, 4, 2, 4),
        };

        _statusItem = new WinForms.ToolStripMenuItem("RAM: —") { Enabled = false };
        var openItem = new WinForms.ToolStripMenuItem("Abrir ClearRAM Pro", null, (_, _) => showWindow())
        {
            Font = new Drawing.Font(font, Drawing.FontStyle.Bold),
        };
        _cleanItem = new WinForms.ToolStripMenuItem("Otimizar agora", null, (_, _) =>
        {
            if (_viewModel.CleanCommand.CanExecute(null))
                _viewModel.CleanCommand.Execute(null);
        });
        _autoCleanItem = new WinForms.ToolStripMenuItem("Auto-limpeza inteligente")
        {
            CheckOnClick = true,
            Checked = viewModel.AutoCleanEnabled,
        };
        _autoCleanItem.CheckedChanged += (_, _) => _viewModel.AutoCleanEnabled = _autoCleanItem.Checked;
        var exitItem = new WinForms.ToolStripMenuItem("Sair", null, (_, _) => exitApplication());

        _menu.Items.AddRange(new WinForms.ToolStripItem[]
        {
            _statusItem,
            new WinForms.ToolStripSeparator(),
            openItem,
            _cleanItem,
            _autoCleanItem,
            new WinForms.ToolStripSeparator(),
            exitItem,
        });

        _notifyIcon = new WinForms.NotifyIcon
        {
            ContextMenuStrip = _menu,
            Text = "ClearRAM Pro",
            Visible = true,
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                showWindow();
        };
        _notifyIcon.BalloonTipClicked += (_, _) => showWindow();

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        UpdateIcon();
    }

    public void ShowNotification(string title, string message)
    {
        if (_disposed)
            return;
        _notifyIcon.ShowBalloonTip(4000, title, message, WinForms.ToolTipIcon.None);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.UsagePercent):
                UpdateIcon();
                break;
            case nameof(MainViewModel.AutoCleanEnabled):
                if (_autoCleanItem.Checked != _viewModel.AutoCleanEnabled)
                    _autoCleanItem.Checked = _viewModel.AutoCleanEnabled;
                break;
            case nameof(MainViewModel.IsCleaning):
                _cleanItem.Enabled = !_viewModel.IsCleaning;
                _cleanItem.Text = _viewModel.IsCleaning ? "Otimizando…" : "Otimizar agora";
                break;
        }
    }

    private void UpdateIcon()
    {
        if (_disposed)
            return;

        double percent = _viewModel.UsagePercent;
        string tooltip = $"ClearRAM Pro — RAM {percent:0}% ({_viewModel.UsedText} de {_viewModel.TotalText})";
        _notifyIcon.Text = tooltip.Length > 127 ? tooltip[..127] : tooltip;
        _statusItem.Text = $"RAM: {percent:0}% em uso · {_viewModel.AvailableText} livres";

        int rounded = (int)Math.Round(percent);
        if (rounded == _lastRenderedPercent)
            return;
        _lastRenderedPercent = rounded;

        nint handle;
        using (var bitmap = RenderIcon(rounded))
            handle = bitmap.GetHicon();

        var icon = Drawing.Icon.FromHandle(handle);
        _notifyIcon.Icon = icon;

        // Libera o ícone anterior (GetHicon cria handles GDI que não são coletados pelo GC).
        _currentIcon?.Dispose();
        if (_currentIconHandle != nint.Zero)
            Win32Native.DestroyIcon(_currentIconHandle);

        _currentIcon = icon;
        _currentIconHandle = handle;
    }

    private static Drawing.Bitmap RenderIcon(int percent)
    {
        const int size = 32;
        var bitmap = new Drawing.Bitmap(size, size, Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Drawing.Graphics.FromImage(bitmap);
        g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.Clear(Drawing.Color.Transparent);

        var (r, gr, b) = HealthPalette.GetRgb(percent);
        using (var path = RoundedRect(new Drawing.RectangleF(0, 0, size, size), 9))
        using (var brush = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, r, gr, b)))
            g.FillPath(brush, path);

        string text = Math.Clamp(percent, 0, 99).ToString();
        using var font = new Drawing.Font("Segoe UI", text.Length > 1 ? 19f : 22f, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
        using var format = new Drawing.StringFormat
        {
            Alignment = Drawing.StringAlignment.Center,
            LineAlignment = Drawing.StringAlignment.Center,
        };
        using var textBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 8, 12, 18));
        g.DrawString(text, font, textBrush, new Drawing.RectangleF(-1, 1, size + 2, size), format);
        return bitmap;
    }

    private static Drawing2D.GraphicsPath RoundedRect(Drawing.RectangleF rect, float radius)
    {
        float d = radius * 2;
        var path = new Drawing2D.GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _currentIcon?.Dispose();
        if (_currentIconHandle != nint.Zero)
            Win32Native.DestroyIcon(_currentIconHandle);
    }

    // ───────────────────────── Menu escuro ─────────────────────────

    private sealed class DarkMenuRenderer : WinForms.ToolStripProfessionalRenderer
    {
        private static readonly Drawing.Color Text = Drawing.Color.FromArgb(232, 236, 241);
        private static readonly Drawing.Color TextDisabled = Drawing.Color.FromArgb(139, 149, 165);

        public DarkMenuRenderer() : base(new DarkColorTable()) => RoundedEdges = false;

        protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Text : TextDisabled;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(WinForms.ToolStripItemImageRenderEventArgs e)
        {
            var rect = new Drawing.Rectangle(e.ImageRectangle.X + 2, e.ImageRectangle.Y + 2, e.ImageRectangle.Width - 4, e.ImageRectangle.Height - 4);
            e.Graphics.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
            using var pen = new Drawing.Pen(Drawing.Color.FromArgb(34, 211, 238), 2f);
            e.Graphics.DrawLines(pen, new[]
            {
                new Drawing.PointF(rect.Left + rect.Width * 0.15f, rect.Top + rect.Height * 0.55f),
                new Drawing.PointF(rect.Left + rect.Width * 0.42f, rect.Top + rect.Height * 0.80f),
                new Drawing.PointF(rect.Left + rect.Width * 0.88f, rect.Top + rect.Height * 0.25f),
            });
        }
    }

    private sealed class DarkColorTable : WinForms.ProfessionalColorTable
    {
        private static readonly Drawing.Color Background = Drawing.Color.FromArgb(22, 26, 33);
        private static readonly Drawing.Color Hover = Drawing.Color.FromArgb(38, 44, 54);
        private static readonly Drawing.Color Border = Drawing.Color.FromArgb(42, 49, 60);

        public override Drawing.Color ToolStripDropDownBackground => Background;
        public override Drawing.Color ImageMarginGradientBegin => Background;
        public override Drawing.Color ImageMarginGradientMiddle => Background;
        public override Drawing.Color ImageMarginGradientEnd => Background;
        public override Drawing.Color MenuBorder => Border;
        public override Drawing.Color MenuItemBorder => Hover;
        public override Drawing.Color MenuItemSelected => Hover;
        public override Drawing.Color MenuItemSelectedGradientBegin => Hover;
        public override Drawing.Color MenuItemSelectedGradientEnd => Hover;
        public override Drawing.Color SeparatorDark => Border;
        public override Drawing.Color SeparatorLight => Background;
        public override Drawing.Color CheckBackground => Background;
        public override Drawing.Color CheckSelectedBackground => Hover;
        public override Drawing.Color CheckPressedBackground => Hover;
    }
}
