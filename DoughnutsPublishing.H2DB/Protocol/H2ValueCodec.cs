using System.Buffers.Binary;
using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace DoughnutsPublishing.H2DB.Protocol;

/// <summary>Reads and writes values and type descriptions in protocol version 20.</summary>
internal static class H2ValueCodec
{
    // Codes that precede a value. They match H2Type up to 25 and then diverge, so the two must never be mixed.
    private const int Null = 0, Boolean = 1, TinyInt = 2, SmallInt = 3, Integer = 4, BigInt = 5, Numeric = 6, Double = 7, Real = 8,
        Time = 9, Date = 10, Timestamp = 11, VarBinary = 12, VarChar = 13, VarCharIgnoreCase = 14, Blob = 15, Clob = 16, ArrayCode = 17,
        JavaObject = 19, Uuid = 20, Char = 21, Geometry = 22, TimestampTz = 24, EnumCode = 25, Interval = 26, Row = 27, Json = 28,
        TimeTz = 29, Binary = 30, DecFloat = 31;

    private const int LobMagic = 0x1234;

    // H2's limit for VARCHAR and VARBINARY; anything longer has to travel as a large object
    private const int MaxInlineLength = 1_048_576;

    public static void Write(H2Writer w, object? value)
    {
        switch (value)
        {
            case null or DBNull: w.Int32(Null); break;
            case bool v: w.Int32(Boolean); w.Bool(v); break;
            case sbyte v: w.Int32(TinyInt); w.Byte(v); break;
            case byte v: w.Int32(SmallInt); w.Int16(v); break;
            case short v: w.Int32(SmallInt); w.Int16(v); break;
            case Enum v: Write(w, Convert.ChangeType(v, Enum.GetUnderlyingType(v.GetType()), CultureInfo.InvariantCulture)); break;
            case ushort v: w.Int32(Integer); w.Int32(v); break;
            case int v: w.Int32(Integer); w.Int32(v); break;
            case uint v: w.Int32(BigInt); w.Int64(v); break;
            case long v: w.Int32(BigInt); w.Int64(v); break;
            case ulong or decimal or BigInteger: w.Int32(Numeric); w.String(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture)); break;
            case double v: w.Int32(Double); w.Double(v); break;
            case float v: w.Int32(Real); w.Single(v); break;
            case char v: w.Int32(VarChar); w.String(v.ToString()); break;
            case string { Length: > MaxInlineLength } v:
                w.Int32(Clob); w.Int64(v.Length); w.ClobChars(v); w.Int32(LobMagic); break;
            case string v: w.Int32(VarChar); w.String(v); break;
            case H2Json v: w.Int32(Json); w.Bytes(Encoding.UTF8.GetBytes(v.Text)); break;
            case byte[] { Length: > MaxInlineLength } v:
                w.Int32(Blob); w.Int64(v.Length); w.Raw(v); w.Int32(LobMagic); break;
            case byte[] v: w.Int32(VarBinary); w.Bytes(v); break;
            case Guid v:
                Span<byte> uuid = stackalloc byte[16];
                v.TryWriteBytes(uuid, bigEndian: true, out _);
                w.Int32(Uuid); w.Raw(uuid); break;
            case DateOnly v: w.Int32(Date); w.Int64(RawDate.Pack(v.Year, v.Month, v.Day)); break;
            case TimeOnly v: w.Int32(Time); w.Int64(v.Ticks * 100); break;
            case H2TimeWithTimeZone v: w.Int32(TimeTz); w.Int64(v.Time.Ticks * 100); w.Int32((int)v.Offset.TotalSeconds); break;
            case DateTime v: w.Int32(Timestamp); WriteDateTime(w, v); break;
            case DateTimeOffset v: w.Int32(TimestampTz); WriteDateTime(w, v.DateTime); w.Int32((int)v.Offset.TotalSeconds); break;
            case TimeSpan v: Write(w, H2Interval.FromTimeSpan(v)); break;
            case H2Interval v:
                w.Int32(Interval);
                w.Byte(v.IsNegative ? ~(int)v.Qualifier : (int)v.Qualifier);
                w.Int64(v.Leading);
                if (v.Qualifier >= H2IntervalQualifier.Second) w.Int64(v.Remaining);
                break;
            case IList v:
                w.Int32(ArrayCode); w.Int32(v.Count);
                foreach (var item in v) Write(w, item);
                break;
            default: throw new NotSupportedException($"A {value.GetType()} cannot be sent as an H2 parameter.");
        }
    }

    private static void WriteDateTime(H2Writer w, DateTime v)
    {
        w.Int64(RawDate.Pack(v.Year, v.Month, v.Day));
        w.Int64(v.TimeOfDay.Ticks * 100);
    }

    /// <summary>Reads a value. <paramref name="type"/> supplies ENUM labels, which are not sent with each value.</summary>
    public static async ValueTask<object?> ReadAsync(H2Reader r, H2TypeInfo? type)
    {
        var code = await r.Int32Async().ConfigureAwait(false);
        switch (code)
        {
            case Null: return null;
            case Boolean: return await r.BoolAsync().ConfigureAwait(false);
            case TinyInt: return (sbyte)await r.ByteAsync().ConfigureAwait(false);
            case SmallInt: return await r.Int16Async().ConfigureAwait(false);
            case Integer: return await r.Int32Async().ConfigureAwait(false);
            case BigInt: return await r.Int64Async().ConfigureAwait(false);
            case Numeric or DecFloat: return new RawNumeric((await r.StringAsync().ConfigureAwait(false))!);
            case Double: return await r.DoubleAsync().ConfigureAwait(false);
            case Real: return await r.SingleAsync().ConfigureAwait(false);
            case Time: return new RawTime(await r.Int64Async().ConfigureAwait(false), null);
            case TimeTz: return new RawTime(await r.Int64Async().ConfigureAwait(false), await r.Int32Async().ConfigureAwait(false));
            case Date: return new RawDate(await r.Int64Async().ConfigureAwait(false));
            case Timestamp: return new RawTimestamp(await r.Int64Async().ConfigureAwait(false), await r.Int64Async().ConfigureAwait(false), null);
            case TimestampTz:
                return new RawTimestamp(await r.Int64Async().ConfigureAwait(false), await r.Int64Async().ConfigureAwait(false), await r.Int32Async().ConfigureAwait(false));
            case VarBinary or Binary or JavaObject or Geometry: return await r.BytesAsync().ConfigureAwait(false);
            case VarChar or VarCharIgnoreCase or Char: return await r.StringAsync().ConfigureAwait(false);
            case Json: return Encoding.UTF8.GetString((await r.BytesAsync().ConfigureAwait(false))!);
            case Uuid: return new Guid(await r.RawAsync(16).ConfigureAwait(false), bigEndian: true);
            case EnumCode:
                var ordinal = await r.Int32Async().ConfigureAwait(false);
                // H2 numbers labels from 1
                var labels = type?.EnumValues ?? [];
                return ordinal >= 1 && ordinal <= labels.Count ? labels[ordinal - 1] : ordinal;
            case Interval:
                int q = (sbyte)await r.ByteAsync().ConfigureAwait(false);
                var negative = q < 0;
                if (negative) q = ~q;
                if (q > (int)H2IntervalQualifier.MinuteToSecond) throw new H2ProtocolException($"Unknown interval qualifier {q}.");
                var leading = await r.Int64Async().ConfigureAwait(false);
                return new H2Interval((H2IntervalQualifier)q, negative, leading, q >= 5 ? await r.Int64Async().ConfigureAwait(false) : 0);
            case Blob or Clob: return await ReadLobAsync(r, code == Clob).ConfigureAwait(false);
            case ArrayCode or Row:
                var count = await r.Int32Async().ConfigureAwait(false);
                H2Reader.CheckLength(count);
                var items = new List<object?>();
                for (var i = 0; i < count; i++)
                {
                    var itemType = code == ArrayCode ? type?.ElementType : i < type?.Fields.Count ? type.Fields[i].Type : null;
                    items.Add(await ReadAsync(r, itemType).ConfigureAwait(false));
                }
                return new RawArray(items.ToArray());
            default: throw new H2ProtocolException($"Unknown value type {code} received from the server.");
        }
    }

    private static async ValueTask<object> ReadLobAsync(H2Reader r, bool clob)
    {
        var length = await r.Int64Async().ConfigureAwait(false);
        if (length == -1)
        {
            await r.Int32Async().ConfigureAwait(false); // table id, only meaningful to the server
            var id = await r.Int64Async().ConfigureAwait(false);
            var mac = await r.BytesAsync().ConfigureAwait(false);
            var bytes = await r.Int64Async().ConfigureAwait(false);
            if (clob) await r.Int64Async().ConfigureAwait(false); // length in characters
            return new RawLobReference(clob, id, mac, bytes);
        }

        H2Reader.CheckLength(length);
        object value = clob ? await r.ClobCharsAsync(length).ConfigureAwait(false) : await r.RawAsync((int)length).ConfigureAwait(false);
        if (await r.Int32Async().ConfigureAwait(false) != LobMagic) throw new H2ProtocolException("A large object did not end where expected.");
        return value;
    }

    public static async ValueTask<H2TypeInfo> ReadTypeAsync(H2Reader r)
    {
        var code = await r.Int32Async().ConfigureAwait(false);
        var type = new H2TypeInfo((H2Type)code);
        switch (type.Type)
        {
            case H2Type.Unknown or H2Type.Null or H2Type.Boolean or H2Type.TinyInt or H2Type.SmallInt or H2Type.Integer or H2Type.BigInt
                or H2Type.Date or H2Type.Uuid:
                break;
            case H2Type.Char or H2Type.VarChar or H2Type.VarCharIgnoreCase or H2Type.Binary or H2Type.VarBinary or H2Type.DecFloat
                or H2Type.JavaObject or H2Type.Json:
                type.Precision = await r.Int32Async().ConfigureAwait(false);
                break;
            case H2Type.Clob or H2Type.Blob:
                type.Precision = await r.Int64Async().ConfigureAwait(false);
                break;
            case H2Type.Numeric:
                type.Precision = await r.Int32Async().ConfigureAwait(false);
                type.Scale = await r.Int32Async().ConfigureAwait(false);
                await r.BoolAsync().ConfigureAwait(false); // declared as DECIMAL rather than NUMERIC
                break;
            case H2Type.Time or H2Type.TimeWithTimeZone or H2Type.Timestamp or H2Type.TimestampWithTimeZone:
                type.Scale = await SmallAsync(r).ConfigureAwait(false);
                break;
            case H2Type.IntervalSecond or H2Type.IntervalDayToSecond or H2Type.IntervalHourToSecond or H2Type.IntervalMinuteToSecond:
                type.Precision = await SmallAsync(r).ConfigureAwait(false);
                type.Scale = await SmallAsync(r).ConfigureAwait(false);
                break;
            case H2Type.Real or H2Type.Double or (>= H2Type.IntervalYear and <= H2Type.IntervalMinuteToSecond):
                type.Precision = await SmallAsync(r).ConfigureAwait(false);
                break;
            case H2Type.Enum:
                var labels = new List<string>();
                for (var n = await r.Int32Async().ConfigureAwait(false); n > 0; n--) labels.Add((await r.StringAsync().ConfigureAwait(false))!);
                type.EnumValues = labels;
                break;
            case H2Type.Geometry:
                var parts = await r.ByteAsync().ConfigureAwait(false);
                if ((parts & 1) != 0) await r.Int16Async().ConfigureAwait(false); // geometry kind
                if ((parts & 2) != 0) await r.Int32Async().ConfigureAwait(false); // SRID
                break;
            case H2Type.Array:
                type.Precision = await r.Int32Async().ConfigureAwait(false);
                type.ElementType = await ReadTypeAsync(r).ConfigureAwait(false);
                break;
            case H2Type.Row:
                var fields = new List<(string, H2TypeInfo)>();
                for (var n = await r.Int32Async().ConfigureAwait(false); n > 0; n--)
                    fields.Add(((await r.StringAsync().ConfigureAwait(false))!, await ReadTypeAsync(r).ConfigureAwait(false)));
                type.Fields = fields;
                break;
            default: throw new H2ProtocolException($"Unknown data type {code} received from the server.");
        }
        return type;
    }

    // One signed byte; -1 means the type's default
    private static async ValueTask<int?> SmallAsync(H2Reader r)
    {
        var v = (sbyte)await r.ByteAsync().ConfigureAwait(false);
        return v < 0 ? null : v;
    }

    public static object? ToClr(object? raw) => raw is IRawValue v ? v.ToClr() : raw;

    public static string? ToText(object? raw) => raw switch
    {
        null => null,
        string s => s,
        bool b => b ? "TRUE" : "FALSE",
        byte[] b => Convert.ToHexStringLower(b),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => raw.ToString()
    };
}
