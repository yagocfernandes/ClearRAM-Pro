using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ClearRAMPro.Helpers;

namespace ClearRAMPro.Views.Controls;

/// <summary>
/// Medidor circular estilo velocímetro (arco de 270°) renderizado em OnRender:
/// trilho, marcações, arco com brilho na cor da paleta de saúde e animação suave de valor.
/// </summary>
public sealed class CircularGauge : FrameworkElement
{
    private const double StartAngle = 135;
    private const double SweepAngle = 270;

    private static readonly Brush DefaultTrackBrush = CreateFrozen(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
    private static readonly Brush TickBrush = CreateFrozen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(CircularGauge),
        new FrameworkPropertyMetadata(0d, OnValueChanged));

    private static readonly DependencyProperty AnimatedValueProperty = DependencyProperty.Register(
        "AnimatedValue", typeof(double), typeof(CircularGauge),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        nameof(Thickness), typeof(double), typeof(CircularGauge),
        new FrameworkPropertyMetadata(16d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(CircularGauge),
        new FrameworkPropertyMetadata(DefaultTrackBrush, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Valor alvo (0–100).</summary>
    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Thickness
    {
        get => (double)GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    public Brush TrackBrush
    {
        get => (Brush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var gauge = (CircularGauge)d;
        double target = Math.Clamp((double)e.NewValue, 0, 100);
        var animation = new DoubleAnimation(target, TimeSpan.FromMilliseconds(700))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        gauge.BeginAnimation(AnimatedValueProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0)
            return;

        double thickness = Thickness;
        double radius = (size - thickness) / 2 - 6; // margem para o brilho
        if (radius <= 0)
            return;

        var center = new Point(ActualWidth / 2, ActualHeight / 2);

        // Trilho
        var trackPen = new Pen(TrackBrush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, trackPen, CreateArc(center, radius, StartAngle, SweepAngle));

        // Marcações a cada 10%
        double tickOuter = radius - thickness / 2 - 8;
        double tickInner = tickOuter - 5;
        var tickPen = new Pen(TickBrush, 1.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        for (int i = 0; i <= 10; i++)
        {
            double angle = StartAngle + SweepAngle * i / 10.0;
            dc.DrawLine(tickPen, PointAt(center, tickInner, angle), PointAt(center, tickOuter, angle));
        }

        double value = Math.Clamp((double)GetValue(AnimatedValueProperty), 0, 100);
        double sweep = SweepAngle * value / 100.0;
        if (sweep < 0.5)
            return;

        Color color = HealthPalette.GetColor(value);
        Color light = Color.FromArgb(255,
            (byte)Math.Min(255, color.R + 45), (byte)Math.Min(255, color.G + 45), (byte)Math.Min(255, color.B + 45));

        var arc = CreateArc(center, radius, StartAngle, sweep);

        // Brilho (glow)
        var glowPen = new Pen(new SolidColorBrush(Color.FromArgb(0x38, color.R, color.G, color.B)), thickness + 10)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        dc.DrawGeometry(null, glowPen, arc);

        // Arco principal com gradiente
        var gradient = new LinearGradientBrush(light, color, new Point(0, 1), new Point(1, 0));
        var valuePen = new Pen(gradient, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, valuePen, arc);

        // Indicador na ponta
        dc.DrawEllipse(Brushes.White, null, PointAt(center, radius, StartAngle + sweep), thickness * 0.22, thickness * 0.22);
    }

    private static Geometry CreateArc(Point center, double radius, double startAngle, double sweep)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(PointAt(center, radius, startAngle), isFilled: false, isClosed: false);
            ctx.ArcTo(PointAt(center, radius, startAngle + sweep), new Size(radius, radius), 0,
                isLargeArc: sweep > 180, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        }
        geometry.Freeze();
        return geometry;
    }

    private static Point PointAt(Point center, double radius, double angleDegrees)
    {
        double rad = angleDegrees * Math.PI / 180.0;
        return new Point(center.X + radius * Math.Cos(rad), center.Y + radius * Math.Sin(rad));
    }

    private static Brush CreateFrozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
