using System.Reflection;

namespace DailyReflectionTray;

// Read the app assembly even when the entry point is the test runner.
internal static class AppInfo
{
    private static readonly Assembly App = typeof(AppInfo).Assembly;
    internal static string Product => App.GetCustomAttribute<AssemblyProductAttribute>()!.Product;
    internal static string Version => App.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
    internal static string Description => App.GetCustomAttribute<AssemblyDescriptionAttribute>()!.Description;
    internal static string Copyright => App.GetCustomAttribute<AssemblyCopyrightAttribute>()!.Copyright;
    internal static string DisplayName => $"{Product} {Version}";
}
