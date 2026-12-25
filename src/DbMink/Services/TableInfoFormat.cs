using System.Globalization;
namespace DbMink.Services;
public static class TableInfoFormat
{
    public static string Text(object? value, string fallback = "—")
        => value is null or DBNull ? fallback : Convert.ToString(value, CultureInfo.InvariantCulture) ?? fallback;
    public static string Count(object? value)
    {
        if (value is null or DBNull) return "—";
        try
        {
            return value switch
            {
                ulong u => u.ToString("N0", CultureInfo.InvariantCulture),
                long l => l.ToString("N0", CultureInfo.InvariantCulture),
                uint ui => ui.ToString("N0", CultureInfo.InvariantCulture),
                int i => i.ToString("N0", CultureInfo.InvariantCulture),
                _ => Convert.ToDecimal(value, CultureInfo.InvariantCulture).ToString("N0", CultureInfo.InvariantCulture)
            };
        }
        catch { return Text(value); }
    }
    public static string Time(object? value)
    {
        if (value is null or DBNull) return "—";
        if (value is DateTime dt) return dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        if (value is DateTimeOffset dto) return dto.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "—";
    }
    public static string Bytes(object? value)
    {
        if (value is null or DBNull) return "—";
        try { return Bytes(Convert.ToInt64(value, CultureInfo.InvariantCulture)); }
        catch { return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "—"; }
    }
    public static string Bytes(long bytes)
    {
        if (bytes < 0) return "—";
        if (bytes == 0) return "0 bytes (0)";
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double size = bytes; int unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        string exact = bytes.ToString("N0", CultureInfo.InvariantCulture);
        return unit == 0 ? $"{exact} bytes ({exact})" : $"{size.ToString("0.00", CultureInfo.InvariantCulture)} {units[unit]} ({exact})";
    }
}
