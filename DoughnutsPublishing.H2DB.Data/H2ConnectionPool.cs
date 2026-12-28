using System.Collections.Concurrent;

namespace DoughnutsPublishing.H2DB.Data;

/// <summary>Open connections of one connection string, kept for reuse: H2 checks the password with a slow hash on every login.</summary>
internal sealed class H2ConnectionPool
{
    // A connection idle for longer is tested before it is handed out, and one idle for much longer is closed.
    private static readonly TimeSpan TestAfter = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CloseAfter = TimeSpan.FromMinutes(5);

    private static readonly ConcurrentDictionary<string, H2ConnectionPool> Pools = new();

    private readonly record struct Idle(H2Connection Connection, long Since);

    private readonly H2ConnectionOptions _options;
    private readonly SemaphoreSlim _slots;
    private readonly int _size;
    private readonly ConcurrentStack<Idle> _idle = new();
    private readonly Timer _cleanup;
    private int _generation;

    private H2ConnectionPool(H2ConnectionOptions options, int size)
    {
        _options = options;
        _size = Math.Max(1, size);
        _slots = new SemaphoreSlim(_size, _size);
        _cleanup = new Timer(_ => CloseIdle(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public static H2ConnectionPool For(string connectionString) => Pools.GetOrAdd(connectionString, static text =>
    {
        var builder = new H2DbConnectionStringBuilder(text);
        return new H2ConnectionPool(builder.ToOptions(), builder.MaxPoolSize);
    });

    /// <summary>Raised by <see cref="ClearAsync"/>: a connection rented before it isn't kept when it comes back.</summary>
    public int Generation => Volatile.Read(ref _generation);

    public async Task<H2Connection> RentAsync(CancellationToken cancellationToken)
    {
        var wait = _options.ConnectTimeout > TimeSpan.Zero ? _options.ConnectTimeout : Timeout.InfiniteTimeSpan;
        if (!await _slots.WaitAsync(wait, cancellationToken).ConfigureAwait(false))
            throw new TimeoutException($"All {_size} pooled H2 connections are in use. Close connections sooner, or raise Max Pool Size.");
        try
        {
            while (_idle.TryPop(out var idle))
            {
                if (idle.Connection.IsOpen && (Elapsed(idle) < TestAfter || await WorksAsync(idle.Connection, cancellationToken).ConfigureAwait(false)))
                    return idle.Connection;
                await idle.Connection.DisposeAsync().ConfigureAwait(false);
            }
            return await H2Connection.OpenAsync(_options, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _slots.Release();
            throw;
        }
    }

    public async Task ReturnAsync(H2Connection connection, int generation, bool reusable)
    {
        try
        {
            if (reusable && connection.IsOpen && !connection.InTransaction && generation == Generation)
                _idle.Push(new Idle(connection, Environment.TickCount64));
            else
                await connection.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _slots.Release();
        }
    }

    private static TimeSpan Elapsed(Idle idle) => TimeSpan.FromMilliseconds(Environment.TickCount64 - idle.Since);

    private static async Task<bool> WorksAsync(H2Connection connection, CancellationToken cancellationToken)
    {
        try
        {
            await connection.QueryScalarAsync("SELECT 1", timeout: TimeSpan.FromSeconds(5), cancellationToken: cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private void CloseIdle()
    {
        var all = new List<Idle>();
        while (_idle.TryPop(out var idle)) all.Add(idle);
        // Oldest first, so that the most recently used one is on top again
        for (var i = all.Count - 1; i >= 0; i--)
        {
            if (Elapsed(all[i]) < CloseAfter) _idle.Push(all[i]);
            else _ = CloseQuietlyAsync(all[i].Connection);
        }
    }

    private static async Task CloseQuietlyAsync(H2Connection connection)
    {
        try { await connection.DisposeAsync().ConfigureAwait(false); }
        catch (Exception) { /* it was going away anyway */ }
    }

    /// <summary>Closes the idle connections; those in use are closed when they are returned.</summary>
    public async Task ClearAsync()
    {
        Interlocked.Increment(ref _generation);
        while (_idle.TryPop(out var idle)) await CloseQuietlyAsync(idle.Connection).ConfigureAwait(false);
    }

    public static async Task ClearAllAsync()
    {
        foreach (var pool in Pools.Values) await pool.ClearAsync().ConfigureAwait(false);
    }
}
