using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using ClearRAMPro.Helpers;

namespace ClearRAMPro.Views.Controls;

/// <summary>
/// Gráfico de área leve (histórico de uso 0–100%), alinhado à direita, com linha de
/// limite de auto-limpeza opcional. Renderizado em OnRender (sem custo de layout).
/// </summary>
public sealed class Sparkline : FrameworkElement
{
    private static readonly Brush GridBrush = Frozen(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));

    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CapacityProperty = DependencyProperty.Register(
        nameof(Capacity), typeof(int), typeof(Sparkline),
        new FrameworkPropertyMetadata(120, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThresholdProperty = DependencyProperty.Register(
        nameof(Threshold), typeof(double), typeof(Sparkline),
        new FrameworkPropertyMetadata(85d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowThresholdProperty = DependencyProperty.Register(
        nameof(ShowThreshold), typeof(bool), typeof(Sparkline),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public int Capacity
    {
        get => (int)GetValue(CapacityProperty);
        set => SetValue(CapacityProperty, value);
    }

    public double Threshold
    {
        get => (double)GetValue(ThresholdProperty);
        set => SetValue(ThresholdProperty, value);
    }

    public bool ShowThreshold
    {
        get => (bool)GetValue(ShowThresholdProperty);
        set => SetValue(ShowThresholdProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0)
            return;

        // Fundo transparente para hit-test e linhas de grade em 25/50/75%.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        var gridPen = new Pen(GridBrush, 1) { DashStyle = new DashStyle(new double[] { 3, 4 }, 0) };
        foreach (double level in new[] { 25d, 50d, 75d })
        {
            double y = Math.Round(YFor(level, h)) + 0.5;
            dc.DrawLine(gridPen, new Point(0, y), new Point(w, y));
        }

        if (ShowThreshold)
        {
            var amber = HealthPalette.GetColor(75);
            var thresholdPen = new Pen(new SolidColorBrush(Color.FromArgb(0x90, amber.R, amber.G, amber.B)), 1)
            {
                DashStyle = new DashStyle(new double[] { 6, 4 }, 0),
            };
            double ty = Math.Round(YFor(Threshold, h)) + 0.5;
            dc.DrawLine(thresholdPen, new Point(0, ty), new Point(w, ty));
        }

        var values = Values;
        if (values == null || values.Count < 2)
            return;

        int capacity = Math.Max(2, Capacity);
        double step = w / (capacity - 1);
        int count = Math.Min(values.Count, capacity);
        int offset = values.Count - count;

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var lc = line.Open())
        using (var ac = area.Open())
        {
            double firstX = w - (count - 1) * step;
            var first = new Point(firstX, YFor(values[offset], h));
            lc.BeginFigure(first, false, false);
            ac.BeginFigure(new Point(firstX, h), true, true);
            ac.LineTo(first, false, false);

            for (int i = 1; i < count; i++)
            {
                var p = new Point(firstX + i * step, YFor(values[offset + i], h));
                lc.LineTo(p, true, true);
                ac.LineTo(p, false, false);
            }

            ac.LineTo(new Point(w, h), false, false);
        }
        line.Freeze();
        area.Freeze();

        Color color = HealthPalette.GetColor(values[^1]);
        var fill = new LinearGradientBrush(
            Color.FromArgb(0x55, color.R, color.G, color.B),
            Color.FromArgb(0x00, color.R, color.G, color.B),
            90);
        dc.DrawGeometry(fill, null, area);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(color), 2) { LineJoin = PenLineJoin.Round }, line);

        // Ponto atual
        dc.DrawEllipse(new SolidColorBrush(color), new Pen(Brushes.White, 1.5), new Point(w - 1, YFor(values[^1], h)), 3.5, 3.5);
    }

    private static double YFor(double percent, double height)
    {
        const double pad = 4;
        double p = Math.Clamp(percent, 0, 100);
        return pad + (height - 2 * pad) * (1 - p / 100.0);
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
