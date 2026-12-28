using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace DoughnutsPublishing.H2DB.Data;

/// <summary>One SQL statement. Parameters are named (<c>@id</c>); with <c>?</c> placeholders they are used in the order added.</summary>
public sealed class H2DbCommand : DbCommand
{
    private CancellationTokenSource? _cancel;
    private string _text = string.Empty;
    private (string Sql, IReadOnlyList<string> Names)? _rewritten;

    public H2DbCommand() { }
    public H2DbCommand(string sql, H2DbConnection? connection = null) { CommandText = sql; Connection = connection; }

    [AllowNull] public override string CommandText { get => _text; set { _text = value ?? string.Empty; _rewritten = null; } }
    /// <summary>Seconds before a statement is stopped; 0 means no limit.</summary>
    public override int CommandTimeout { get; set; } = 30;
    public override CommandType CommandType
    {
        get => CommandType.Text;
        set { if (value != CommandType.Text) throw new NotSupportedException("Only CommandType.Text is supported. Use CALL for procedures."); }
    }
    public override bool DesignTimeVisible { get; set; }
    public override UpdateRowSource UpdatedRowSource { get; set; }
    public new H2DbConnection? Connection { get; set; }
    public new H2DbParameterCollection Parameters { get; } = new();
    protected override DbConnection? DbConnection { get => Connection; set => Connection = (H2DbConnection?)value; }
    protected override DbParameterCollection DbParameterCollection => Parameters;
    protected override DbTransaction? DbTransaction { get; set; }

    protected override DbParameter CreateDbParameter() => new H2DbParameter();
    public override void Prepare() { }
    public override void Cancel()
    {
        try { _cancel?.Cancel(); }
        catch (ObjectDisposedException) { /* it finished meanwhile */ }
    }

    private object?[] Values(IReadOnlyList<string> names)
    {
        if (names.Count == 0) return Parameters.Cast<H2DbParameter>().Select(p => p.Value).ToArray();
        return names.Select(name => Parameters.IndexOf(name) is >= 0 and var i
            ? ((H2DbParameter)Parameters[i]).Value
            : throw new InvalidOperationException($"The command uses @{name} but has no such parameter.")).ToArray();
    }

    public override int ExecuteNonQuery() => Sync.Run(ExecuteNonQueryAsync(CancellationToken.None));

    public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        var reader = await ExecuteAsync(CommandBehavior.Default, cancellationToken).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false)) return reader.RecordsAffected;
    }

    public override object? ExecuteScalar() => Sync.Run(ExecuteScalarAsync(CancellationToken.None));

    public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
    {
        var reader = await ExecuteAsync(CommandBehavior.Default, cancellationToken).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) && reader.FieldCount > 0 ? reader.GetValue(0) : null;
    }

    public new H2DbDataReader ExecuteReader(CommandBehavior behavior = CommandBehavior.Default) => Sync.Run(ExecuteAsync(behavior, CancellationToken.None));
    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => ExecuteReader(behavior);
    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken) =>
        await ExecuteAsync(behavior, cancellationToken).ConfigureAwait(false);

    private async Task<H2DbDataReader> ExecuteAsync(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        var connection = Connection ?? throw new InvalidOperationException("The command has no connection.");
        if (_text.Length == 0) throw new InvalidOperationException("The command has no text.");
        var (sql, names) = _rewritten ??= ParameterSql.Rewrite(_text);
        var values = Values(names);
        var timeout = TimeSpan.FromSeconds(CommandTimeout);

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cancel = cancel;
        try
        {
            return await connection.RunAsync(async driver =>
            {
                var statement = await driver.PrepareAsync(sql, cancel.Token).ConfigureAwait(false);
                try
                {
                    if (statement.IsQuery)
                    {
                        var result = await statement.QueryAsync(values, timeout, cancel.Token).ConfigureAwait(false);
                        return connection.ActiveReader = new H2DbDataReader(connection, statement, result, -1, behavior);
                    }
                    var count = await statement.ExecuteAsync(values, timeout, cancel.Token).ConfigureAwait(false);
                    return new H2DbDataReader(connection, statement, null, (int)Math.Min(count, int.MaxValue), behavior);
                }
                catch
                {
                    await statement.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            _cancel = null;
        }
    }
}
