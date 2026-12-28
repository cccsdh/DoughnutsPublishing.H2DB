using System.Collections;
using System.Data;
using System.Data.Common;

namespace DoughnutsPublishing.H2DB.Data;

/// <summary>The rows of a query, or for any other statement no rows and its <see cref="RecordsAffected"/>.</summary>
public sealed class H2DbDataReader : DbDataReader
{
    private readonly H2DbConnection _connection;
    private readonly H2Statement _statement;
    private readonly H2Result? _result;
    private readonly CommandBehavior _behavior;
    private bool? _first; // outcome of a read ahead, for HasRows
    private bool _closed;

    internal H2DbDataReader(H2DbConnection connection, H2Statement statement, H2Result? result, int recordsAffected, CommandBehavior behavior)
    {
        _connection = connection;
        _statement = statement;
        _result = result;
        _behavior = behavior;
        RecordsAffected = recordsAffected;
    }

    private H2Result Result => _closed ? throw new InvalidOperationException("The reader is closed.") : _result ?? throw new InvalidOperationException("The statement returned no rows.");

    public override int RecordsAffected { get; }
    public override int FieldCount => _result?.Columns.Count ?? 0;
    public override int Depth => 0;
    public override bool IsClosed => _closed;
    /// <summary>Whether there are rows. Reads the first one ahead.</summary>
    public override bool HasRows => _result != null && (_hasRows ??= _first ??= Sync.Run(ReadCoreAsync(CancellationToken.None)));
    private bool? _hasRows;

    public override bool Read() => Sync.Run(ReadAsync(CancellationToken.None));

    public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
    {
        if (_closed) throw new InvalidOperationException("The reader is closed.");
        if (_result == null) return false;
        if (_first is { } first)
        {
            _first = null;
            return first;
        }
        var read = await ReadCoreAsync(cancellationToken).ConfigureAwait(false);
        _hasRows ??= read;
        return read;
    }

    private Task<bool> ReadCoreAsync(CancellationToken cancellationToken) => _connection.RunAsync(_ => _result!.ReadAsync(cancellationToken));

    public override bool NextResult() => false;
    public override Task<bool> NextResultAsync(CancellationToken cancellationToken) => Task.FromResult(false);

    public override string GetName(int ordinal) => Result.Columns[ordinal].Name;
    public override int GetOrdinal(string name)
    {
        try { return Result.GetOrdinal(name); }
        catch (ArgumentException ex) { throw new IndexOutOfRangeException(ex.Message, ex); }
    }
    public override string GetDataTypeName(int ordinal) => Result.Columns[ordinal].Type.Type.ToString();

    public override Type GetFieldType(int ordinal) => Result.Columns[ordinal].Type.Type switch
    {
        H2Type.Boolean => typeof(bool),
        H2Type.TinyInt => typeof(sbyte),
        H2Type.SmallInt => typeof(short),
        H2Type.Integer => typeof(int),
        H2Type.BigInt => typeof(long),
        H2Type.Numeric or H2Type.DecFloat => typeof(decimal),
        H2Type.Real => typeof(float),
        H2Type.Double => typeof(double),
        H2Type.Date => typeof(DateOnly),
        H2Type.Time => typeof(TimeOnly),
        H2Type.TimeWithTimeZone => typeof(H2TimeWithTimeZone),
        H2Type.Timestamp => typeof(DateTime),
        H2Type.TimestampWithTimeZone => typeof(DateTimeOffset),
        H2Type.Uuid => typeof(Guid),
        H2Type.Binary or H2Type.VarBinary or H2Type.Blob or H2Type.JavaObject or H2Type.Geometry => typeof(byte[]),
        H2Type.Array or H2Type.Row => typeof(object[]),
        H2Type.Char or H2Type.VarChar or H2Type.VarCharIgnoreCase or H2Type.Clob or H2Type.Enum or H2Type.Json => typeof(string),
        >= H2Type.IntervalYear and <= H2Type.IntervalMinuteToSecond => typeof(H2Interval),
        _ => typeof(object)
    };

    public override bool IsDBNull(int ordinal) => Result.IsNull(ordinal);
    public override object GetValue(int ordinal) => Result.GetValue(ordinal) ?? DBNull.Value;
    public override int GetValues(object[] values)
    {
        var n = Math.Min(values.Length, FieldCount);
        for (var i = 0; i < n; i++) values[i] = GetValue(i);
        return n;
    }

    public override T GetFieldValue<T>(int ordinal)
    {
        if (Result.IsNull(ordinal))
        {
            if (typeof(T) == typeof(DBNull) || typeof(T) == typeof(object)) return (T)(object)DBNull.Value;
            if (default(T) is null && Nullable.GetUnderlyingType(typeof(T)) != null) return default!;
            throw new InvalidCastException($"Column '{GetName(ordinal)}' is NULL.");
        }
        if (typeof(T) == typeof(Stream)) return (T)(object)GetStream(ordinal);
        if (typeof(T) == typeof(char)) return (T)(object)GetChar(ordinal);
        return Result.Get<T>(ordinal);
    }

    public override bool GetBoolean(int ordinal) => GetFieldValue<bool>(ordinal);
    public override byte GetByte(int ordinal) => GetFieldValue<byte>(ordinal);
    public override short GetInt16(int ordinal) => GetFieldValue<short>(ordinal);
    public override int GetInt32(int ordinal) => GetFieldValue<int>(ordinal);
    public override long GetInt64(int ordinal) => GetFieldValue<long>(ordinal);
    public override float GetFloat(int ordinal) => GetFieldValue<float>(ordinal);
    public override double GetDouble(int ordinal) => GetFieldValue<double>(ordinal);
    public override decimal GetDecimal(int ordinal) => GetFieldValue<decimal>(ordinal);
    public override string GetString(int ordinal) => GetFieldValue<string>(ordinal);
    public override Guid GetGuid(int ordinal) => GetFieldValue<Guid>(ordinal);
    public override DateTime GetDateTime(int ordinal) => GetFieldValue<DateTime>(ordinal);
    public override char GetChar(int ordinal) => GetString(ordinal) is { Length: 1 } s ? s[0] : throw new InvalidCastException("The value is not a single character.");
    public override Stream GetStream(int ordinal) => new MemoryStream(GetFieldValue<byte[]>(ordinal), writable: false);
    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) =>
        Copy(GetFieldValue<byte[]>(ordinal), dataOffset, buffer, bufferOffset, length);
    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) =>
        Copy(GetString(ordinal).ToCharArray(), dataOffset, buffer, bufferOffset, length);

    private static long Copy<T>(T[] data, long offset, T[]? buffer, int bufferOffset, int length)
    {
        if (buffer == null) return data.Length;
        var n = Math.Max(0, Math.Min(length, data.Length - offset));
        Array.Copy(data, offset, buffer, bufferOffset, n);
        return n;
    }

    public override object this[int ordinal] => GetValue(ordinal);
    public override object this[string name] => GetValue(GetOrdinal(name));
    public override IEnumerator GetEnumerator() => new DbEnumerator(this, closeReader: false);

    public override void Close() => Sync.Run(CloseAsync());

    public override async Task CloseAsync()
    {
        if (_closed) return;
        _closed = true;
        if (ReferenceEquals(_connection.ActiveReader, this)) _connection.ActiveReader = null;
        await _connection.RunAsync(async _ =>
        {
            if (_result != null) await _result.DisposeAsync().ConfigureAwait(false);
            await _statement.DisposeAsync().ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
        if (_behavior.HasFlag(CommandBehavior.CloseConnection)) await _connection.CloseAsync().ConfigureAwait(false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Close();
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync() => await CloseAsync().ConfigureAwait(false);
}
