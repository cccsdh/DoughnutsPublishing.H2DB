using System.Data;
using System.Data.Common;

namespace DoughnutsPublishing.H2DB.Data;

public sealed class H2DbTransaction : DbTransaction
{
    private readonly bool _restoreIsolation;
    private H2DbConnection? _connection;

    internal H2DbTransaction(H2DbConnection connection, IsolationLevel isolationLevel, bool restoreIsolation)
    {
        _connection = connection;
        IsolationLevel = isolationLevel;
        _restoreIsolation = restoreIsolation;
    }

    public override IsolationLevel IsolationLevel { get; }
    protected override DbConnection? DbConnection => _connection;
    public override bool SupportsSavepoints => true;

    private H2DbConnection Active => _connection ?? throw new InvalidOperationException("The transaction has ended.");

    public override void Commit() => Sync.Run(CommitAsync());
    public override Task CommitAsync(CancellationToken cancellationToken = default) => EndAsync(c => c.CommitAsync(cancellationToken));
    public override void Rollback() => Sync.Run(RollbackAsync());
    public override Task RollbackAsync(CancellationToken cancellationToken = default) => EndAsync(c => c.RollbackAsync());

    private async Task EndAsync(Func<H2Connection, Task> end)
    {
        var connection = Active;
        await connection.RunAsync(async c =>
        {
            await end(c).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
        connection.CurrentTransaction = null;
        _connection = null;
        if (_restoreIsolation)
        {
            await connection.RunAsync(c => c.ExecuteAsync("SET SESSION CHARACTERISTICS AS TRANSACTION ISOLATION LEVEL READ COMMITTED")).ConfigureAwait(false);
        }
    }

    public override void Save(string savepointName) => Sync.Run(SaveAsync(savepointName));
    public override Task SaveAsync(string savepointName, CancellationToken cancellationToken = default) => SqlAsync("SAVEPOINT ", savepointName, cancellationToken);
    public override void Rollback(string savepointName) => Sync.Run(RollbackAsync(savepointName));
    public override Task RollbackAsync(string savepointName, CancellationToken cancellationToken = default) => SqlAsync("ROLLBACK TO SAVEPOINT ", savepointName, cancellationToken);
    public override void Release(string savepointName) => Sync.Run(ReleaseAsync(savepointName));
    public override Task ReleaseAsync(string savepointName, CancellationToken cancellationToken = default) => SqlAsync("RELEASE SAVEPOINT ", savepointName, cancellationToken);

    private Task SqlAsync(string sql, string name, CancellationToken cancellationToken) =>
        Active.RunAsync(c => c.ExecuteAsync(sql + "\"" + name.Replace("\"", "\"\"") + "\"", cancellationToken: cancellationToken));

    protected override void Dispose(bool disposing)
    {
        if (disposing) Sync.Run(DisposeAsync().AsTask());
        base.Dispose(disposing);
    }

    /// <summary>Rolls back unless the transaction was committed.</summary>
    public override async ValueTask DisposeAsync()
    {
        if (_connection is not { } connection) return;
        try
        {
            if (connection.State == ConnectionState.Open && connection.Driver is { IsOpen: true, InTransaction: true }) await RollbackAsync().ConfigureAwait(false);
        }
        finally
        {
            connection.CurrentTransaction = null;
            _connection = null;
        }
    }
}
