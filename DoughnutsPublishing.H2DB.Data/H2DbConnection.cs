using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace DoughnutsPublishing.H2DB.Data;

/// <summary>
/// A connection to an H2 server. Closing it returns the underlying connection to a pool, with an unfinished transaction
/// rolled back; settings changed with SQL (<c>SET ...</c>) stay in effect for the next user.
/// </summary>
/// <remarks>
/// The driver is asynchronous. The blocking members wait for it on the calling thread, so prefer the Async ones in servers.
/// </remarks>
public sealed class H2DbConnection : DbConnection
{
    private string _connectionString = string.Empty;
    private H2ConnectionPool? _pool;
    private int _poolGeneration;
    private H2Connection? _connection;
    private string? _serverVersion;
    private ConnectionState _state;

    public H2DbConnection() { }
    public H2DbConnection(string? connectionString) => ConnectionString = connectionString;

    [AllowNull]
    public override string ConnectionString
    {
        get => _connectionString;
        set
        {
            if (_state != ConnectionState.Closed) throw new InvalidOperationException("Close the connection before changing its connection string.");
            _connectionString = value ?? string.Empty;
        }
    }

    public override string Database => new H2DbConnectionStringBuilder(_connectionString).Database;
    public override string DataSource
    {
        get
        {
            var b = new H2DbConnectionStringBuilder(_connectionString);
            return $"{b.Server}:{b.Port}";
        }
    }

    public override string ServerVersion => _serverVersion ??= (string)Sync.Run(Driver.QueryScalarAsync("SELECT H2VERSION()"))!;
    public override ConnectionState State => _state;
    public override bool CanCreateBatch => false;
    protected override DbProviderFactory DbProviderFactory => H2DbProviderFactory.Instance;

    internal H2DbTransaction? CurrentTransaction { get; set; }
    internal H2DbDataReader? ActiveReader { get; set; }

    /// <summary>The driver's connection, for features ADO.NET has no name for. Only valid while this connection is open.</summary>
    public H2Connection Driver => _connection ?? throw new InvalidOperationException("The connection is not open.");

    public override void Open() => Sync.Run(OpenAsync(CancellationToken.None));

    public override async Task OpenAsync(CancellationToken cancellationToken)
    {
        if (_state != ConnectionState.Closed) throw new InvalidOperationException("The connection is already open.");
        if (_connectionString.Length == 0) throw new InvalidOperationException("Set ConnectionString first.");
        _state = ConnectionState.Connecting;
        try
        {
            var builder = new H2DbConnectionStringBuilder(_connectionString);
            _pool = builder.Pooling ? H2ConnectionPool.For(_connectionString) : null;
            _poolGeneration = _pool?.Generation ?? 0;
            _connection = _pool != null
                ? await _pool.RentAsync(cancellationToken).ConfigureAwait(false)
                : await H2Connection.OpenAsync(builder.ToOptions(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _state = ConnectionState.Closed;
            if (H2DbException.Wrap(ex) is { } wrapped) throw wrapped;
            throw;
        }
        _state = ConnectionState.Open;
        OnStateChange(new StateChangeEventArgs(ConnectionState.Closed, ConnectionState.Open));
    }

    public override void Close() => Sync.Run(CloseAsync());

    public override async Task CloseAsync()
    {
        if (_connection is not { } connection) return;
        var reusable = true;
        try
        {
            if (ActiveReader != null) await ActiveReader.DisposeAsync().ConfigureAwait(false);
            if (CurrentTransaction != null) await CurrentTransaction.DisposeAsync().ConfigureAwait(false);
            // One begun with SQL or through the driver
            if (connection is { InTransaction: true, IsOpen: true }) await connection.RollbackAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The server rolls back when the connection goes away, which it now does
            reusable = false;
        }
        _connection = null;
        CurrentTransaction = null;
        ActiveReader = null;
        _state = ConnectionState.Closed;
        if (_pool != null) await _pool.ReturnAsync(connection, _poolGeneration, reusable).ConfigureAwait(false);
        else await connection.DisposeAsync().ConfigureAwait(false);
        OnStateChange(new StateChangeEventArgs(ConnectionState.Open, ConnectionState.Closed));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Close();
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Runs a driver call, turning its errors into <see cref="H2DbException"/>.</summary>
    internal async Task<T> RunAsync<T>(Func<H2Connection, Task<T>> call)
    {
        try
        {
            return await call(Driver).ConfigureAwait(false);
        }
        catch (Exception ex) when (H2DbException.Wrap(ex) is { } wrapped)
        {
            // The server went away: the other idle connections are as dead as this one
            if (_connection is { IsOpen: false } && _pool != null) await _pool.ClearAsync().ConfigureAwait(false);
            throw wrapped;
        }
    }

    public new H2DbCommand CreateCommand() => new() { Connection = this };
    protected override DbCommand CreateDbCommand() => CreateCommand();

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
        Sync.Run(BeginAsync(isolationLevel, CancellationToken.None));

    protected override async ValueTask<DbTransaction> BeginDbTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken) =>
        await BeginAsync(isolationLevel, cancellationToken).ConfigureAwait(false);

    private async Task<H2DbTransaction> BeginAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken)
    {
        if (CurrentTransaction != null) throw new InvalidOperationException("A transaction is already active on this connection.");
        var level = isolationLevel switch
        {
            IsolationLevel.Unspecified or IsolationLevel.ReadCommitted => "READ COMMITTED",
            IsolationLevel.ReadUncommitted => "READ UNCOMMITTED",
            IsolationLevel.RepeatableRead => "REPEATABLE READ",
            IsolationLevel.Snapshot => "SNAPSHOT",
            IsolationLevel.Serializable => "SERIALIZABLE",
            _ => throw new NotSupportedException($"H2 has no isolation level {isolationLevel}.")
        };
        var changed = level != "READ COMMITTED";
        await RunAsync(async c =>
        {
            if (changed) await c.ExecuteAsync("SET SESSION CHARACTERISTICS AS TRANSACTION ISOLATION LEVEL " + level, cancellationToken: cancellationToken).ConfigureAwait(false);
            await c.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
        return CurrentTransaction = new H2DbTransaction(this, isolationLevel == IsolationLevel.Unspecified ? IsolationLevel.ReadCommitted : isolationLevel, changed);
    }

    public override void ChangeDatabase(string databaseName) => throw new NotSupportedException("An H2 connection belongs to one database. Open another connection.");

    /// <summary>Closes the idle pooled connections of this connection string.</summary>
    public static Task ClearPoolAsync(H2DbConnection connection) => H2ConnectionPool.For(connection._connectionString).ClearAsync();

    /// <summary>Closes all idle pooled connections.</summary>
    public static Task ClearAllPoolsAsync() => H2ConnectionPool.ClearAllAsync();
}

/// <summary>Waits for driver calls. They never resume on the caller's context, so blocking on them cannot deadlock.</summary>
internal static class Sync
{
    public static T Run<T>(Task<T> task) => task.GetAwaiter().GetResult();
    public static void Run(Task task) => task.GetAwaiter().GetResult();
}
