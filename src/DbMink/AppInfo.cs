using System.Reflection;

namespace DbMink;

internal static class AppInfo
{
    private static readonly string Channel =
        typeof(AppInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "BuildChannel")?.Value ?? "Production";

    public static bool IsDevelopment { get; } =
        string.Equals(Channel, "Development", StringComparison.OrdinalIgnoreCase);
    public static string DisplayName => IsDevelopment ? "DbMink Dev" : "DbMink";
    public static string DataFolderName => IsDevelopment ? "DbMink Dev" : "DbMink";
    public static string Version => typeof(AppInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
