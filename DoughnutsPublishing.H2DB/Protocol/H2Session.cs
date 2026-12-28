using System.Net.Security;
using System.Net.Sockets;

namespace DoughnutsPublishing.H2DB.Protocol;

/// <summary>One protocol conversation with a server: framing, object ids, cancellation. Not concerned with the public API.</summary>
internal sealed class H2Session : IAsyncDisposable
{
    private const int ProtocolVersion = 20;

    private const int OpClose = 1, OpExecuteQuery = 2, OpExecuteUpdate = 3, OpCloseCommand = 4, OpFetchRows = 5, OpCloseResult = 7,
        OpChangeId = 9, OpSetId = 12, OpCancelStatement = 13, OpSetAutoCommit = 15, OpReadLob = 17, OpPrepare = 18;

    private const int StatusError = 0, StatusOk = 1, StatusClosed = 2, StatusOkStateChanged = 3;

    private const int ConnectionBrokenError = 90067, DatabaseClosedError = 90098;

    // The server only remembers its most recent objects (64 by default) and silently forgets older ones, so anything still
    // in use is renumbered before it gets that old.
    private const int MaxObjectAge = 40;
    private const int MaxOpenResults = 32;

    private static readonly TimeSpan CancelGrace = TimeSpan.FromSeconds(10);
    // H2 delays its answer to a wrong password, by a few seconds after repeated failures
    private static readonly TimeSpan RefusalWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CancelInterval = TimeSpan.FromMilliseconds(500);

    private readonly H2ConnectionOptions _options;
    private readonly string _sessionId = H2Auth.NewSessionId();
    private readonly TcpClient _client;
    private readonly Stream _stream;
    private readonly H2Writer _w;
    private readonly H2Reader _r;
    private readonly LinkedList<ResultHandle> _results = new();
    private int _busy;
    private int _nextId = 1;

    private H2Session(H2ConnectionOptions options, TcpClient client, Stream stream)
    {
        _options = options;
        _client = client;
        _stream = stream;
        _w = new H2Writer(stream);
        _r = new H2Reader(stream);
    }

    public bool AutoCommit { get; private set; } = true;
    public bool IsBroken { get; private set; }

    internal sealed class CommandHandle(string sql)
    {
        public string Sql => sql;
        public int Id;
        public bool Prepared;
        public bool IsQuery;
        public IReadOnlyList<H2TypeInfo> Parameters = [];
    }

    internal sealed class ResultHandle
    {
        public int Id;
        public H2Column[] Columns = [];
        /// <summary>-1 while the server is still producing rows.</summary>
        public long RowCount;
        public long RowsRead;
        public bool Complete;
        public LinkedListNode<ResultHandle>? Node;
        public readonly Queue<object?[]> Rows = new();
    }

    // ---- connecting ----

    public static async Task<H2Session> ConnectAsync(H2ConnectionOptions options, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (options.ConnectTimeout > TimeSpan.Zero) cts.CancelAfter(options.ConnectTimeout);
        H2Session? session = null;
        try
        {
            session = await GreetAsync(options, cts.Token).ConfigureAwait(false);
            try
            {
                await session.LogInAsync(cts.Token).ConfigureAwait(false);
            }
            catch (IOException ex) when (ex is not H2ProtocolException)
            {
                // The server can refuse the login and close while the message above is on its way. The connection is then
                // reset, which may discard the server's explanation.
                session.Break();
                await ThrowRefusalAsync(options, cts.Token).ConfigureAwait(false);
                throw;
            }
            session._r.Abort = CancellationToken.None;
            return session;
        }
        catch (Exception ex)
        {
            session?.Break();
            if (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
                throw new TimeoutException($"No answer from the H2 server at {options.Server}:{options.Port} within {options.ConnectTimeout.TotalSeconds:0.#} seconds.", ex);
            throw;
        }
    }

    /// <summary>Connects again, but only listens, so that nothing can get in the way of an error. Returns if there is none.</summary>
    private static async Task ThrowRefusalAsync(H2ConnectionOptions options, CancellationToken cancellationToken)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(RefusalWait);
        H2Session? session = null;
        try
        {
            session = await GreetAsync(options, wait.Token).ConfigureAwait(false);
            await session.ReadStatusAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            session?.Break();
        }
    }

    private static async Task<(TcpClient, Stream)> OpenSocketAsync(H2ConnectionOptions options, CancellationToken cancellationToken)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            await client.ConnectAsync(options.Server, options.Port, cancellationToken).ConfigureAwait(false);
            if (!options.Ssl) return (client, client.GetStream());

            var ssl = new SslStream(client.GetStream());
            var auth = new SslClientAuthenticationOptions { TargetHost = options.Server };
            if (options.TrustServerCertificate) auth.RemoteCertificateValidationCallback = (_, _, _, _) => true;
            await ssl.AuthenticateAsClientAsync(auth, cancellationToken).ConfigureAwait(false);
            return (client, ssl);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>Opens a connection up to the point where the server has accepted the protocol and starts to log the user in.</summary>
    private static async Task<H2Session> GreetAsync(H2ConnectionOptions options, CancellationToken cancellationToken)
    {
        var (client, stream) = await OpenSocketAsync(options, cancellationToken).ConfigureAwait(false);
        var session = new H2Session(options, client, stream);
        session._r.Abort = cancellationToken;
        try
        {
            await session.SendGreetingAsync(cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch
        {
            session.Break();
            throw;
        }
    }

    private async Task SendGreetingAsync(CancellationToken cancellationToken)
    {
        var user = _options.User.ToUpperInvariant();
        _w.Int32(ProtocolVersion);
        _w.Int32(ProtocolVersion);
        _w.String(_options.Database);
        _w.String($"jdbc:h2:{(_options.Ssl ? "ssl" : "tcp")}://{_options.Server}:{_options.Port}/{_options.Database}");
        _w.String(user);
        _w.Bytes(H2Auth.HashPassword(user, _options.Password));
        _w.Bytes(null); // file encryption password

        var settings = new Dictionary<string, string>(_options.Settings, StringComparer.OrdinalIgnoreCase);
        if (!_options.Create) settings["IFEXISTS"] = "TRUE";
        _w.Int32(settings.Count);
        foreach (var (key, value) in settings)
        {
            _w.String(key.ToUpperInvariant());
            _w.String(value);
        }
        await _w.FlushAsync(cancellationToken).ConfigureAwait(false);
        await ReadStatusAsync().ConfigureAwait(false);
        var version = await _r.Int32Async().ConfigureAwait(false);
        if (version != ProtocolVersion) throw new H2ProtocolException($"The server chose protocol {version}; this driver needs {ProtocolVersion} (H2 2.0.202 or later).");
    }

    private async Task LogInAsync(CancellationToken cancellationToken)
    {
        // The server logs the user in only now, so this is where a wrong password is reported
        _w.Int32(OpSetId);
        _w.String(_sessionId);
        _w.String(LocalTimeZone());
        await _w.FlushAsync(cancellationToken).ConfigureAwait(false);
        await ReadStatusAsync().ConfigureAwait(false);
        AutoCommit = await _r.BoolAsync().ConfigureAwait(false);
    }

    private static string LocalTimeZone()
    {
        var zone = TimeZoneInfo.Local;
        if (zone.HasIanaId) return zone.Id;
        return TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : "UTC";
    }

    // ---- operations ----

    public Task PrepareAsync(CommandHandle command, CancellationToken cancellationToken) =>
        RunAsync(async io =>
        {
            await PrepareCoreAsync(command, io).ConfigureAwait(false);
            return true;
        }, null, TimeSpan.Zero, cancellationToken);

    private async Task PrepareCoreAsync(CommandHandle command, CancellationToken io)
    {
        if (command.Prepared) CloseCommand(command);
        var id = NewId();
        _w.Int32(OpPrepare);
        _w.Int32(id);
        _w.String(command.Sql);
        await _w.FlushAsync(io).ConfigureAwait(false);
        await ReadStatusAsync().ConfigureAwait(false);
        command.IsQuery = await _r.BoolAsync().ConfigureAwait(false);
        await _r.BoolAsync().ConfigureAwait(false); // read-only
        await _r.Int32Async().ConfigureAwait(false); // kind of command
        var types = new H2TypeInfo[await _r.Int32Async().ConfigureAwait(false)];
        for (var i = 0; i < types.Length; i++)
        {
            types[i] = await H2ValueCodec.ReadTypeAsync(_r).ConfigureAwait(false);
            await _r.Int32Async().ConfigureAwait(false); // nullability
        }
        command.Parameters = types;
        command.Id = id;
        command.Prepared = true;
    }

    /// <summary>Executes a command. Returns its result when it is a query, otherwise the number of affected rows.</summary>
    public Task<(ResultHandle? Result, long Count)> ExecuteAsync(CommandHandle command, IReadOnlyList<object?> parameters, long maxRows, int fetchSize,
        TimeSpan timeout, CancellationToken cancellationToken) =>
        RunAsync<(ResultHandle?, long)>(async io =>
        {
            // Too old to be sure the server still has it
            if (!command.Prepared || _nextId - command.Id > MaxObjectAge) await PrepareCoreAsync(command, io).ConfigureAwait(false);
            if (parameters.Count != command.Parameters.Count)
                throw new ArgumentException($"The statement has {command.Parameters.Count} parameter(s) but {parameters.Count} value(s) were given.");
            if (command.IsQuery && _results.Count >= MaxOpenResults)
                throw new InvalidOperationException($"More than {MaxOpenResults} results are open on this connection. Dispose results that are no longer needed.");

            // Taken before anything is written: allocating an id can itself queue messages
            var resultId = command.IsQuery ? NewId() : 0;
            var start = _w.Pending;
            try
            {
                _w.Int32(command.IsQuery ? OpExecuteQuery : OpExecuteUpdate);
                _w.Int32(command.Id);
                if (command.IsQuery)
                {
                    _w.Int32(resultId);
                    _w.Int64(maxRows);
                    _w.Int32(fetchSize);
                }
                _w.Int32(parameters.Count);
                foreach (var p in parameters) H2ValueCodec.Write(_w, p);
                if (!command.IsQuery) _w.Int32(0); // no generated keys
            }
            catch
            {
                _w.Rewind(start);
                throw;
            }
            await _w.FlushAsync(io).ConfigureAwait(false);
            await ReadStatusAsync(allowClosed: !command.IsQuery).ConfigureAwait(false);

            if (!command.IsQuery)
            {
                var count = await _r.Int64Async().ConfigureAwait(false);
                AutoCommit = await _r.BoolAsync().ConfigureAwait(false);
                return (null, count);
            }

            var result = new ResultHandle { Id = resultId, Columns = new H2Column[await _r.Int32Async().ConfigureAwait(false)] };
            result.RowCount = await _r.Int64Async().ConfigureAwait(false);
            for (var i = 0; i < result.Columns.Length; i++) result.Columns[i] = await ReadColumnAsync().ConfigureAwait(false);
            result.Node = _results.AddLast(result);
            await ReadRowsAsync(result, fetchSize).ConfigureAwait(false);
            return (result, -1);
        }, command, timeout, cancellationToken);

    public Task FetchAsync(ResultHandle result, int fetchSize, CommandHandle command, CancellationToken cancellationToken) =>
        RunAsync(async io =>
        {
            RenumberOldResults();
            var count = result.RowCount < 0 ? fetchSize : (int)Math.Min(fetchSize, result.RowCount - result.RowsRead);
            _w.Int32(OpFetchRows);
            _w.Int32(result.Id);
            _w.Int32(count);
            await _w.FlushAsync(io).ConfigureAwait(false);
            await ReadStatusAsync().ConfigureAwait(false);
            await ReadRowsAsync(result, fetchSize).ConfigureAwait(false);
            return true;
        }, command, TimeSpan.Zero, cancellationToken);

    private async Task ReadRowsAsync(ResultHandle result, int fetchSize)
    {
        var expected = result.RowCount < 0 ? fetchSize : Math.Min(fetchSize, result.RowCount - result.RowsRead);
        for (; expected > 0; expected--)
        {
            var marker = (sbyte)await _r.ByteAsync().ConfigureAwait(false);
            if (marker == 0) { result.Complete = true; break; }
            if (marker == -1)
            {
                Release(result);
                throw await ReadErrorAsync().ConfigureAwait(false);
            }
            if (marker != 1) throw new H2ProtocolException($"Unexpected row marker {marker}.");
            var row = new object?[result.Columns.Length];
            for (var i = 0; i < row.Length; i++) row[i] = await H2ValueCodec.ReadAsync(_r, result.Columns[i].Type).ConfigureAwait(false);
            result.Rows.Enqueue(row);
            result.RowsRead++;
        }
        if (result.RowCount >= 0 && result.RowsRead >= result.RowCount) result.Complete = true;
    }

    private async Task<H2Column> ReadColumnAsync()
    {
        var alias = await _r.StringAsync().ConfigureAwait(false);
        var schema = await _r.StringAsync().ConfigureAwait(false);
        var table = await _r.StringAsync().ConfigureAwait(false);
        var column = await _r.StringAsync().ConfigureAwait(false);
        var type = await H2ValueCodec.ReadTypeAsync(_r).ConfigureAwait(false);
        var identity = await _r.BoolAsync().ConfigureAwait(false);
        var nullable = await _r.Int32Async().ConfigureAwait(false);
        return new H2Column(alias ?? column ?? string.Empty, schema, table, column, type, identity, nullable switch { 0 => false, 1 => true, _ => null });
    }

    public Task<object> ReadLobAsync(RawLobReference lob, CancellationToken cancellationToken) =>
        RunAsync<object>(async io =>
        {
            H2Reader.CheckLength(lob.ByteLength);
            var data = new byte[lob.ByteLength];
            var offset = 0;
            while (offset < data.Length)
            {
                _w.Int32(OpReadLob);
                _w.Int64(lob.LobId);
                _w.Bytes(lob.Mac);
                _w.Int64(offset);
                _w.Int32(Math.Min(data.Length - offset, 64 * 1024));
                await _w.FlushAsync(io).ConfigureAwait(false);
                await ReadStatusAsync().ConfigureAwait(false);
                var n = await _r.Int32Async().ConfigureAwait(false);
                if (n <= 0 || n > data.Length - offset) throw new H2ProtocolException("The server returned less large object data than it announced.");
                (await _r.RawAsync(n).ConfigureAwait(false)).CopyTo(data, offset);
                offset += n;
            }
            return lob.IsClob ? System.Text.Encoding.UTF8.GetString(data) : data;
        }, null, TimeSpan.Zero, cancellationToken);

    public Task SetAutoCommitAsync(bool value, CancellationToken cancellationToken) =>
        RunAsync(async io =>
        {
            _w.Int32(OpSetAutoCommit);
            _w.Bool(value);
            await _w.FlushAsync(io).ConfigureAwait(false);
            await ReadStatusAsync().ConfigureAwait(false);
            AutoCommit = value;
            return true;
        }, null, TimeSpan.Zero, cancellationToken);

    public Task CloseAsync(ResultHandle result) => result.Node == null || IsBroken ? Task.CompletedTask : RunAsync(async io =>
    {
        _w.Int32(OpCloseResult);
        _w.Int32(result.Id);
        Release(result);
        await _w.FlushAsync(io).ConfigureAwait(false);
        return true;
    }, null, TimeSpan.Zero, CancellationToken.None);

    public Task CloseAsync(CommandHandle command) => !command.Prepared || IsBroken ? Task.CompletedTask : RunAsync(async io =>
    {
        CloseCommand(command);
        await _w.FlushAsync(io).ConfigureAwait(false);
        return true;
    }, null, TimeSpan.Zero, CancellationToken.None);

    private void CloseCommand(CommandHandle command)
    {
        _w.Int32(OpCloseCommand);
        _w.Int32(command.Id);
        command.Prepared = false;
    }

    private void Release(ResultHandle result)
    {
        if (result.Node == null) return;
        _results.Remove(result.Node);
        result.Node = null;
    }

    private int NewId()
    {
        RenumberOldResults();
        return _nextId++;
    }

    private void RenumberOldResults()
    {
        while (_results.First is { } first && _nextId - first.Value.Id > MaxObjectAge)
        {
            _w.Int32(OpChangeId);
            _w.Int32(first.Value.Id);
            _w.Int32(_nextId);
            first.Value.Id = _nextId++;
            _results.RemoveFirst();
            _results.AddLast(first);
        }
    }

    // ---- replies ----

    private async Task ReadStatusAsync(bool allowClosed = false)
    {
        var status = await _r.Int32Async().ConfigureAwait(false);
        switch (status)
        {
            case StatusOk or StatusOkStateChanged: return;
            case StatusError: throw await ReadErrorAsync().ConfigureAwait(false);
            case StatusClosed:
                // SHUTDOWN and similar statements succeed and end the session; anything later will fail
                IsBroken = true;
                if (!allowClosed) throw new IOException("The H2 server closed the session.");
                return;
            default: throw new H2ProtocolException($"Unexpected status {status}. Is this an H2 server?");
        }
    }

    private async Task<H2Exception> ReadErrorAsync()
    {
        var state = await _r.StringAsync().ConfigureAwait(false);
        var message = await _r.StringAsync().ConfigureAwait(false);
        var sql = await _r.StringAsync().ConfigureAwait(false);
        var code = await _r.Int32Async().ConfigureAwait(false);
        var trace = await _r.StringAsync().ConfigureAwait(false);
        if (code is ConnectionBrokenError or DatabaseClosedError) IsBroken = true;
        return new H2Exception(state, message ?? "The H2 server reported an error.", sql, code, trace);
    }

    // ---- running, timing out and cancelling ----

    /// <summary>
    /// Runs one exchange. On cancellation or timeout the server is asked to stop, and its reply is still read: skipping it
    /// would leave the connection out of step. A server that does not answer in time costs the connection.
    /// </summary>
    private async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> exchange, CommandHandle? cancellable, TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsBroken) throw new InvalidOperationException("The connection to the H2 server is closed or broken. Open a new one.");
        if (Interlocked.Exchange(ref _busy, 1) != 0)
            throw new InvalidOperationException("Another operation is running on this connection. Use one connection per concurrent operation.");
        try
        {
            if (!cancellationToken.CanBeCanceled && timeout <= TimeSpan.Zero) return await Guarded(CancellationToken.None).ConfigureAwait(false);

            using var abort = new CancellationTokenSource();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (timeout > TimeSpan.Zero) stop.CancelAfter(timeout);
            _r.Abort = abort.Token;
            var work = Guarded(abort.Token);
            try
            {
                var stopRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                await using var registration = stop.Token.Register(() => stopRequested.TrySetResult()).ConfigureAwait(false);
                if (await Task.WhenAny(work, stopRequested.Task).ConfigureAwait(false) != work)
                {
                    abort.CancelAfter(CancelGrace);
                    while (!work.IsCompleted)
                    {
                        // Repeated, because a request that arrives just before execution starts has no effect
                        if (cancellable is { Id: > 0 }) await SendCancelAsync(cancellable.Id, abort.Token).ConfigureAwait(false);
                        await Task.WhenAny(work, Task.Delay(CancelInterval)).ConfigureAwait(false);
                    }
                    // A late request must not hit the next execution, so that one gets a new id
                    if (cancellable is { Prepared: true } && !IsBroken) CloseCommand(cancellable);
                }
                return await work.ConfigureAwait(false);
            }
            catch (Exception ex) when (stop.IsCancellationRequested && ex is OperationCanceledException or H2Exception { SqlState: "57014" })
            {
                if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException("The operation was cancelled.", ex, cancellationToken);
                if (stop.IsCancellationRequested) throw new TimeoutException($"The statement did not finish within {timeout.TotalSeconds:0.###} seconds.", ex);
                throw;
            }
            finally
            {
                _r.Abort = CancellationToken.None;
            }
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }

        // Errors the server reports leave the conversation in step, and so does bad input caught before sending.
        // Anything else does not.
        async Task<T> Guarded(CancellationToken io)
        {
            try
            {
                return await exchange(io).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not (H2Exception or ArgumentException or InvalidOperationException or NotSupportedException))
            {
                Break();
                throw;
            }
        }
    }

    private async Task SendCancelAsync(int commandId, CancellationToken cancellationToken)
    {
        try
        {
            var (client, stream) = await OpenSocketAsync(_options, cancellationToken).ConfigureAwait(false);
            using (client)
            {
                var w = new H2Writer(stream);
                w.Int32(ProtocolVersion);
                w.Int32(ProtocolVersion);
                w.String(null);
                w.String(null);
                w.String(_sessionId);
                w.Int32(OpCancelStatement);
                w.Int32(commandId);
                await w.FlushAsync(cancellationToken).ConfigureAwait(false);
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or System.Security.Authentication.AuthenticationException)
        {
            // Best effort: the grace period decides what happens if the server cannot be reached
        }
    }

    private void Break()
    {
        IsBroken = true;
        _client.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (!IsBroken && Interlocked.Exchange(ref _busy, 1) == 0)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                _r.Abort = cts.Token;
                _w.Int32(OpClose);
                await _w.FlushAsync(cts.Token).ConfigureAwait(false);
                // Waiting for the answer means the database file is released once this returns
                await _r.Int32Async().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // Already gone
            }
        }
        Break();
        await _stream.DisposeAsync().ConfigureAwait(false);
    }
}
