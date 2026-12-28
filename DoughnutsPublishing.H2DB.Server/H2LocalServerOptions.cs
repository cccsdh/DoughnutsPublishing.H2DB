namespace DoughnutsPublishing.H2DB.Server;

/// <summary>How the H2 engine for a database file is started. The defaults suit most applications.</summary>
public sealed record H2LocalServerOptions
{
    /// <summary>
    /// The java executable or the folder of a Java installation (11 or later). When null: the bundled runtime package, then
    /// JAVA_HOME, then the PATH.
    /// </summary>
    public string? JavaPath { get; init; }

    /// <summary>A different H2 jar, for a file written by an H2 version the bundled one cannot open.</summary>
    public string? H2JarPath { get; init; }

    /// <summary>Extra options for the Java process, e.g. -Xmx1g.</summary>
    public IReadOnlyList<string> JavaArguments { get; init; } = [];

    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(30);
}
