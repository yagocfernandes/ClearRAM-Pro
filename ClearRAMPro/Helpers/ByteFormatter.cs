using System;
using System.Globalization;

namespace ClearRAMPro.Helpers;

public static class ByteFormatter
{
    private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB" };

    /// <summary>Formata bytes de forma legível: "512 MB", "11,6 GB" (cultura atual).</summary>
    public static string Format(double bytes)
    {
        double value = Math.Abs(bytes);
        int unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        string number = value.ToString(unit >= 3 ? "0.0" : "0", CultureInfo.CurrentCulture);
        return (bytes < 0 ? "-" : string.Empty) + number + " " + Units[unit];
    }

    public static string Format(ulong bytes) => Format((double)bytes);
    public static string Format(long bytes) => Format((double)bytes);

    public static long ToMegabytes(ulong bytes) => (long)(bytes / (1024UL * 1024UL));
    public static long ToMegabytes(long bytes) => bytes / (1024L * 1024L);
}
