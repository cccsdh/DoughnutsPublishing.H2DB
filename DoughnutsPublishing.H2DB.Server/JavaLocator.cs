namespace DoughnutsPublishing.H2DB.Server;

internal static class JavaLocator
{
    private static string Executable => OperatingSystem.IsWindows() ? "java.exe" : "java";

    /// <summary>
    /// Next to the application's files. A single-file application may unpack those to a temporary folder; the engine then
    /// stays beside the executable itself.
    /// </summary>
    public static string EngineDirectory { get; } = new[] { AppContext.BaseDirectory, Path.GetDirectoryName(Environment.ProcessPath) }
        .Where(d => !string.IsNullOrEmpty(d)).Select(d => Path.Combine(d!, "h2db")).FirstOrDefault(Directory.Exists) ?? Path.Combine(AppContext.BaseDirectory, "h2db");

    public static string Find(string? configured)
    {
        if (configured != null)
            return InHome(configured) ?? (File.Exists(configured) ? configured : throw new FileNotFoundException($"No Java found at '{configured}'.", configured));

        var home = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (InHome(Path.Combine(EngineDirectory, "runtime")) is { } bundled)
        {
            // NuGet packages do not keep the executable flag
            const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(bundled) & execute) == 0)
                File.SetUnixFileMode(bundled, File.GetUnixFileMode(bundled) | execute);
            return bundled;
        }
        if (!string.IsNullOrWhiteSpace(home) && InHome(home) is { } installed) return installed;

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim('"'), Executable);
            if (File.Exists(candidate)) return candidate;
        }

        throw new FileNotFoundException("Opening an H2 database file needs Java 11 or later, and none was found. Add the DoughnutsPublishing.H2DB.Server.Runtime package "
            + "for your platform to ship a runtime with your application, or install Java and set JAVA_HOME.");
    }

    private static string? InHome(string home)
    {
        var path = Path.Combine(home, "bin", Executable);
        return File.Exists(path) ? path : null;
    }
}
