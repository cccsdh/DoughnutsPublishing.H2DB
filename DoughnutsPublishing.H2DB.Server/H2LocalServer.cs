namespace DoughnutsPublishing.H2DB.Server;

/// <summary>
/// Opens H2 database files. Each open file is served by an H2 engine in a hidden Java process, which is shared by everything
/// in this application that uses the file and stops when the last user is done, or when the application ends.
/// </summary>
/// <remarks>Only one application can have a file open. To share a database between applications, run an H2 server.</remarks>
public sealed class H2LocalServer : IAsyncDisposable
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Shared> Running = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private readonly Shared _shared;
    private int _disposed;

    private sealed class Shared(string file, H2LocalServerOptions options, EngineProcess engine)
    {
        public string File => file;
        public H2LocalServerOptions Options => options;
        public EngineProcess Engine => engine;
        public int Users;
    }

    private H2LocalServer(Shared shared) => _shared = shared;

    /// <summary>Full path of the database, without the .mv.db extension.</summary>
    public string File => _shared.File;

    internal int ProcessId => _shared.Engine.ProcessId;

    /// <summary>Connects to the file. Set the user and password (and Create, for a new database) before opening.</summary>
    public H2ConnectionOptions CreateConnectionOptions() => new() { Server = "127.0.0.1", Port = _shared.Engine.Port, Database = _shared.Engine.Key };

    /// <summary>
    /// Starts an engine for the file, or joins the one already running. Holding on to the returned object keeps the engine
    /// warm between connections. The file itself is opened by the first connection.
    /// </summary>
    public static async Task<H2LocalServer> StartAsync(string file, H2LocalServerOptions? options = null, CancellationToken cancellationToken = default)
    {
        var path = NormalizePath(file);
        options ??= new H2LocalServerOptions();
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Running.TryGetValue(path, out var shared) && shared.Engine.HasExited)
            {
                Running.Remove(path);
                shared = null;
            }
            if (shared == null)
            {
                shared = new Shared(path, options, await EngineProcess.StartAsync(path, options, cancellationToken).ConfigureAwait(false));
                Running[path] = shared;
            }
            else if (options.H2JarPath != null && options.H2JarPath != shared.Options.H2JarPath)
            {
                throw new InvalidOperationException($"'{path}' is already open with a different H2 version.");
            }
            shared.Users++;
            return new H2LocalServer(shared);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Opens a connection string that names either a File or a server Database.</summary>
    public static Task<H2Connection> OpenConnectionAsync(string connectionString, H2LocalServerOptions? serverOptions = null, CancellationToken cancellationToken = default) =>
        OpenConnectionAsync(H2ConnectionOptions.Parse(connectionString), serverOptions, cancellationToken);

    /// <inheritdoc cref="OpenConnectionAsync(string, H2LocalServerOptions?, CancellationToken)"/>
    public static async Task<H2Connection> OpenConnectionAsync(H2ConnectionOptions options, H2LocalServerOptions? serverOptions = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.File == null) return await H2Connection.OpenAsync(options, cancellationToken).ConfigureAwait(false);

        var server = await StartAsync(options.File, serverOptions, cancellationToken).ConfigureAwait(false);
        try
        {
            var target = options.Clone();
            var local = server.CreateConnectionOptions();
            target.File = null;
            target.Ssl = false;
            (target.Server, target.Port, target.Database) = (local.Server, local.Port, local.Database);
            var connection = await H2Connection.OpenAsync(target, cancellationToken).ConfigureAwait(false);
            connection.OnDisposed = server.DisposeAsync;
            return connection;
        }
        catch
        {
            await server.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal static string NormalizePath(string file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        if (file == "~" || file.StartsWith("~/", StringComparison.Ordinal) || file.StartsWith("~\\", StringComparison.Ordinal))
            file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), file[1..].TrimStart('/', '\\'));
        if (file.EndsWith(".mv.db", StringComparison.OrdinalIgnoreCase)) file = file[..^6];
        // ';' would start H2 settings, which can run SQL (INIT=...)
        if (file.AsSpan().IndexOfAny(";\r\n") >= 0) throw new ArgumentException("A database file path cannot contain ';' or line breaks.", nameof(file));
        return Path.GetFullPath(file);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (--_shared.Users > 0) return;
            if (Running.TryGetValue(_shared.File, out var current) && current == _shared) Running.Remove(_shared.File);
            // Inside the gate, so reopening the file at once does not find it still locked
            await _shared.Engine.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }
}
