using System;
using System.Windows.Media;

namespace ClearRAMPro.Helpers;

/// <summary>
/// Paleta de saúde compartilhada pelo medidor, gráfico, chips e ícone da bandeja:
/// esmeralda (saudável) → âmbar (alto) → vermelho (crítico), com interpolação suave.
/// </summary>
public static class HealthPalette
{
    private static readonly (double At, byte R, byte G, byte B)[] Stops =
    {
        (0, 16, 185, 129),    // #10B981 esmeralda
        (55, 16, 185, 129),
        (72, 245, 158, 11),   // #F59E0B âmbar
        (88, 239, 68, 68),    // #EF4444 vermelho
        (100, 239, 68, 68),
    };

    public static (byte R, byte G, byte B) GetRgb(double percent)
    {
        double p = Math.Clamp(percent, 0, 100);
        for (int i = 1; i < Stops.Length; i++)
        {
            if (p <= Stops[i].At)
            {
                var a = Stops[i - 1];
                var b = Stops[i];
                double t = b.At - a.At <= 0 ? 0 : (p - a.At) / (b.At - a.At);
                return (Lerp(a.R, b.R, t), Lerp(a.G, b.G, t), Lerp(a.B, b.B, t));
            }
        }

        var last = Stops[^1];
        return (last.R, last.G, last.B);
    }

    public static Color GetColor(double percent, byte alpha = 255)
    {
        var (r, g, b) = GetRgb(percent);
        return Color.FromArgb(alpha, r, g, b);
    }

    public static string GetLabel(double percent) => percent switch
    {
        < 60 => "Saudável",
        < 80 => "Moderado",
        < 90 => "Alto",
        _ => "Crítico",
    };

    private static byte Lerp(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * t);
}
