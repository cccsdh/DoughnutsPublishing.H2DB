using DoughnutsPublishing.H2DB.Protocol;

namespace DoughnutsPublishing.H2DB;

/// <summary>
/// A connection to an H2 server, using H2's own protocol. Runs one operation at a time; use a connection per concurrent task.
/// Disposing it rolls back an unfinished transaction.
/// </summary>
public sealed class H2Connection : IAsyncDisposable
{
    private readonly H2ConnectionOptions _options;
    private readonly H2Session _session;
    private bool _restoreAutoCommit;
    private bool _disposed;

    private H2Connection(H2ConnectionOptions options, H2Session session)
    {
        _options = options;
        _session = session;
    }

    /// <summary>Runs after the session has ended. The local server host uses it to know when its engine is no longer needed.</summary>
    internal Func<ValueTask>? OnDisposed { get; set; }

    internal H2ConnectionOptions Options => _options;

    /// <summary>False once the connection was closed or can no longer be used.</summary>
    public bool IsOpen => !_disposed && !_session.IsBroken;

    /// <summary>True between <see cref="BeginTransactionAsync"/> and the matching commit or rollback.</summary>
    public bool InTransaction { get; private set; }

    public static Task<H2Connection> OpenAsync(string connectionString, CancellationToken cancellationToken = default) =>
        OpenAsync(H2ConnectionOptions.Parse(connectionString), cancellationToken);

    public static async Task<H2Connection> OpenAsync(H2ConnectionOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (options.File != null)
            throw new NotSupportedException("Opening a database file needs an engine. Add the DoughnutsPublishing.H2DB.Server package and use H2LocalServer.OpenConnectionAsync.");
        var copy = options.Clone();
        return new H2Connection(copy, await H2Session.ConnectAsync(copy, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Blocking version of <see cref="OpenAsync(string, CancellationToken)"/>.</summary>
    public static H2Connection Open(string connectionString) => Task.Run(() => OpenAsync(connectionString)).GetAwaiter().GetResult();

    /// <summary>
    /// Runs SQL and returns the number of affected rows, or -1 for a query, whose rows are discarded. Parameters replace each
    /// <c>?</c> in order.
    /// </summary>
    public async Task<long> ExecuteAsync(string sql, IReadOnlyList<object?>? parameters = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var statement = await PrepareAsync(sql, cancellationToken).ConfigureAwait(false);
        await using (statement.ConfigureAwait(false))
            return await statement.ExecuteAsync(parameters, timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs a query. Dispose the result when done with it.</summary>
    public async Task<H2Result> QueryAsync(string sql, IReadOnlyList<object?>? parameters = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var statement = await PrepareAsync(sql, cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await statement.QueryAsync(parameters, timeout, cancellationToken).ConfigureAwait(false);
            result.OwnedStatement = statement;
            return result;
        }
        catch
        {
            await statement.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>The first column of the first row, or null when there is no row.</summary>
    public async Task<object?> QueryScalarAsync(string sql, IReadOnlyList<object?>? parameters = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var result = await QueryAsync(sql, parameters, timeout, cancellationToken).ConfigureAwait(false);
        await using (result.ConfigureAwait(false))
            return await result.ReadAsync(cancellationToken).ConfigureAwait(false) ? result.GetValue(0) : null;
    }

    /// <summary>Prepares SQL for repeated execution.</summary>
    public async Task<H2Statement> PrepareAsync(string sql, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var command = new H2Session.CommandHandle(sql);
        await _session.PrepareAsync(command, cancellationToken).ConfigureAwait(false);
        return new H2Statement(_session, command, _options);
    }

    /// <summary>Starts a transaction. H2 commits it implicitly when most DDL statements run.</summary>
    public async Task BeginTransactionAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (InTransaction) throw new InvalidOperationException("A transaction is already active.");
        _restoreAutoCommit = _session.AutoCommit;
        await _session.SetAutoCommitAsync(false, cancellationToken).ConfigureAwait(false);
        InTransaction = true;
    }

    /// <summary>Commits. If this fails the transaction stays active, so it can be rolled back.</summary>
    public Task CommitAsync(CancellationToken cancellationToken = default)
    {
        // Cancelling halfway would leave it unknown whether the data was saved
        cancellationToken.ThrowIfCancellationRequested();
        return EndTransactionAsync("COMMIT");
    }

    public Task RollbackAsync() => EndTransactionAsync("ROLLBACK");

    private async Task EndTransactionAsync(string sql)
    {
        if (!InTransaction) throw new InvalidOperationException("No transaction is active.");
        try
        {
            await ExecuteAsync(sql, timeout: TimeSpan.Zero).ConfigureAwait(false);
        }
        catch when (_session.IsBroken)
        {
            // The server rolls back when a connection is lost
            InTransaction = false;
            throw;
        }
        InTransaction = false;
        if (_restoreAutoCommit) await _session.SetAutoCommitAsync(true, CancellationToken.None).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _session.DisposeAsync().ConfigureAwait(false);
        if (OnDisposed != null) await OnDisposed().ConfigureAwait(false);
    }
}
