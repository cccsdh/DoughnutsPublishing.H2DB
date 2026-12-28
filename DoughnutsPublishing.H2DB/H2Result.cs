using DoughnutsPublishing.H2DB.Protocol;

namespace DoughnutsPublishing.H2DB;

/// <summary>
/// The rows of a query, read forward only and fetched in batches. Other statements may run on the same connection while a
/// result is open.
/// </summary>
/// <remarks>
/// Values arrive as: BOOLEAN bool, TINYINT sbyte, SMALLINT short, INTEGER int, BIGINT long, NUMERIC and DECFLOAT decimal,
/// REAL float, DOUBLE double, character types, CLOB, ENUM and JSON string, binary types, BLOB and GEOMETRY byte[], UUID Guid,
/// DATE DateOnly, TIME TimeOnly, TIME WITH TIME ZONE <see cref="H2TimeWithTimeZone"/>, TIMESTAMP DateTime (unspecified kind),
/// TIMESTAMP WITH TIME ZONE DateTimeOffset, INTERVAL <see cref="H2Interval"/>, ARRAY and ROW object?[].
/// A value the .NET type cannot hold exactly makes <see cref="GetValue(int)"/> throw OverflowException;
/// <see cref="GetString(int)"/> always returns it in full.
/// </remarks>
public sealed class H2Result : IAsyncDisposable
{
    private readonly H2Session _session;
    private readonly H2Session.CommandHandle _command;
    private readonly H2Session.ResultHandle _result;
    private readonly int _fetchSize;
    private object?[]? _row;
    private bool _disposed;

    internal H2Result(H2Session session, H2Session.CommandHandle command, H2Session.ResultHandle result, int fetchSize)
    {
        _session = session;
        _command = command;
        _result = result;
        _fetchSize = fetchSize;
    }

    internal H2Statement? OwnedStatement { get; set; }

    public IReadOnlyList<H2Column> Columns => _result.Columns;

    /// <summary>Moves to the next row. Large objects in the row are loaded into memory.</summary>
    public async Task<bool> ReadAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _row = null;
        if (_result.Rows.Count == 0 && !_result.Complete)
            await _session.FetchAsync(_result, _fetchSize, _command, cancellationToken).ConfigureAwait(false);
        if (!_result.Rows.TryDequeue(out var row)) return false;
        for (var i = 0; i < row.Length; i++) row[i] = await LoadAsync(row[i], cancellationToken).ConfigureAwait(false);
        _row = row;
        return true;
    }

    private async ValueTask<object?> LoadAsync(object? value, CancellationToken cancellationToken)
    {
        if (value is RawLobReference lob) return await _session.ReadLobAsync(lob, cancellationToken).ConfigureAwait(false);
        if (value is RawArray array)
            for (var i = 0; i < array.Items.Length; i++) array.Items[i] = await LoadAsync(array.Items[i], cancellationToken).ConfigureAwait(false);
        return value;
    }

    /// <summary>Position of a column by name: an exact match first, then ignoring case.</summary>
    public int GetOrdinal(string name)
    {
        var i = Array.FindIndex(_result.Columns, c => c.Name == name);
        if (i < 0) i = Array.FindIndex(_result.Columns, c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 ? i : throw new ArgumentException($"The result has no column '{name}'.", nameof(name));
    }

    private object? Raw(int column) => (_row ?? throw new InvalidOperationException("There is no current row. Call ReadAsync first."))[column];

    public bool IsNull(int column) => Raw(column) == null;
    public object? GetValue(int column) => H2ValueCodec.ToClr(Raw(column));
    public object? GetValue(string name) => GetValue(GetOrdinal(name));
    /// <summary>The value as text, exactly as stored. Null stays null.</summary>
    public string? GetString(int column) => H2ValueCodec.ToText(Raw(column));
    public string? GetString(string name) => GetString(GetOrdinal(name));

    /// <summary>
    /// The value as <typeparamref name="T"/>, converting between number types when nothing is lost to overflow. NULL needs a
    /// nullable type.
    /// </summary>
    public T Get<T>(int column)
    {
        var raw = Raw(column);
        if (raw == null)
            return default(T) is null ? default! : throw new InvalidCastException($"Column '{Columns[column].Name}' is NULL. Use a nullable type.");
        if (typeof(T) == typeof(string)) return (T)(object)H2ValueCodec.ToText(raw)!;
        var value = H2ValueCodec.ToClr(raw)!;
        if (value is T typed) return typed;
        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        if (value is H2Interval interval && target == typeof(TimeSpan)) return (T)(object)interval.ToTimeSpan();
        if (value is DateOnly date && target == typeof(DateTime)) return (T)(object)date.ToDateTime(TimeOnly.MinValue);
        if (value is IConvertible and not string and not bool and not DateTime && target.IsPrimitive | target == typeof(decimal) && target != typeof(bool) && target != typeof(char))
        {
            // Convert would round 1.5 to 2 without a word
            if (target != typeof(double) && target != typeof(float) && target != typeof(decimal) && value is decimal or double or float
                && Convert.ToDouble(value) % 1 != 0)
                throw new InvalidCastException($"{value} is not a whole number and cannot be read as {target.Name}.");
            return (T)Convert.ChangeType(value, target, System.Globalization.CultureInfo.InvariantCulture);
        }
        throw new InvalidCastException($"Column '{Columns[column].Name}' holds a {value.GetType().Name}, not a {target.Name}.");
    }

    public T Get<T>(string name) => Get<T>(GetOrdinal(name));

    /// <summary>Copies the current row.</summary>
    public object?[] GetValues() => Enumerable.Range(0, Columns.Count).Select(GetValue).ToArray();

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _row = null;
        await _session.CloseAsync(_result).ConfigureAwait(false);
        if (OwnedStatement != null) await OwnedStatement.DisposeAsync().ConfigureAwait(false);
    }
}
