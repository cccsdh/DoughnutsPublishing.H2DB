using DoughnutsPublishing.H2DB.Protocol;

namespace DoughnutsPublishing.H2DB;

/// <summary>SQL prepared on the server. It can be executed any number of times with different parameters.</summary>
public sealed class H2Statement : IAsyncDisposable
{
    private readonly H2Session _session;
    private readonly H2Session.CommandHandle _command;
    private readonly H2ConnectionOptions _options;
    private bool _disposed;

    internal H2Statement(H2Session session, H2Session.CommandHandle command, H2ConnectionOptions options)
    {
        _session = session;
        _command = command;
        _options = options;
    }

    public string Sql => _command.Sql;
    /// <summary>True when the statement returns rows.</summary>
    public bool IsQuery => _command.IsQuery;
    /// <summary>The types the server expects for each <c>?</c>, as far as it can tell.</summary>
    public IReadOnlyList<H2TypeInfo> Parameters => _command.Parameters;

    /// <summary>Returns the number of affected rows, or -1 for a query, whose rows are discarded.</summary>
    public async Task<long> ExecuteAsync(IReadOnlyList<object?>? parameters = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var (result, count) = await _session.ExecuteAsync(_command, parameters ?? [], 0, 1, timeout ?? _options.CommandTimeout, cancellationToken).ConfigureAwait(false);
        if (result != null) await _session.CloseAsync(result).ConfigureAwait(false);
        return count;
    }

    public async Task<H2Result> QueryAsync(IReadOnlyList<object?>? parameters = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsQuery) throw new InvalidOperationException("The statement does not return rows. Use ExecuteAsync.");
        var (result, _) = await _session.ExecuteAsync(_command, parameters ?? [], 0, _options.FetchSize, timeout ?? _options.CommandTimeout, cancellationToken).ConfigureAwait(false);
        return new H2Result(_session, _command, result!, _options.FetchSize);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _session.CloseAsync(_command).ConfigureAwait(false);
    }
}
