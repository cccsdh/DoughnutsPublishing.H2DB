using System.Data;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.H2DB.EntityFrameworkCore.Storage;

/// <summary>.NET types and the H2 types that store them.</summary>
public sealed class H2TypeMappingSource(TypeMappingSourceDependencies dependencies, RelationalTypeMappingSourceDependencies relationalDependencies)
    : RelationalTypeMappingSource(dependencies, relationalDependencies)
{
    // H2's limit for VARCHAR and VARBINARY
    private const int MaxInlineLength = 1_048_576;

    private static readonly RelationalTypeMapping
        Bool = new H2BoolTypeMapping("BOOLEAN"),
        SByte = new SByteTypeMapping("TINYINT", DbType.SByte),
        Byte = new ByteTypeMapping("SMALLINT", DbType.Byte),
        Short = new ShortTypeMapping("SMALLINT", DbType.Int16),
        UShort = new UShortTypeMapping("INTEGER", DbType.UInt16),
        Int = new IntTypeMapping("INTEGER", DbType.Int32),
        UInt = new UIntTypeMapping("BIGINT", DbType.UInt32),
        Long = new LongTypeMapping("BIGINT", DbType.Int64),
        ULong = new ULongTypeMapping("NUMERIC(20,0)", DbType.UInt64),
        Float = new FloatTypeMapping("REAL", DbType.Single),
        Double = new DoubleTypeMapping("DOUBLE PRECISION", DbType.Double),
        Decimal = new DecimalTypeMapping("NUMERIC(18,2)", DbType.Decimal, 18, 2),
        Char = new CharTypeMapping("VARCHAR(1)", DbType.String),
        Text = new StringTypeMapping("CLOB", DbType.String),
        KeyText = new StringTypeMapping("VARCHAR", DbType.String),
        Blob = new ByteArrayTypeMapping("BLOB", DbType.Binary),
        KeyBytes = new ByteArrayTypeMapping("VARBINARY", DbType.Binary),
        Uuid = new H2GuidTypeMapping("UUID"),
        Timestamp = new H2DateTimeTypeMapping("TIMESTAMP(7)"),
        TimestampTz = new H2DateTimeOffsetTypeMapping("TIMESTAMP(7) WITH TIME ZONE"),
        Date = new DateOnlyTypeMapping("DATE", DbType.Date),
        Time = new TimeOnlyTypeMapping("TIME(7)", DbType.Time),
        Interval = new H2TimeSpanTypeMapping("INTERVAL DAY(8) TO SECOND(7)");

    private static readonly Dictionary<Type, RelationalTypeMapping> ByClrType = new[]
    {
        Bool, SByte, Byte, Short, UShort, Int, UInt, Long, ULong, Float, Double, Decimal, Char, Uuid, Timestamp, TimestampTz, Date, Time, Interval
    }.ToDictionary(m => m.ClrType);

    private static readonly Dictionary<string, RelationalTypeMapping[]> ByStoreType = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BOOLEAN"] = [Bool], ["TINYINT"] = [SByte], ["SMALLINT"] = [Short, Byte], ["INTEGER"] = [Int, UShort], ["INT"] = [Int, UShort],
        ["BIGINT"] = [Long, UInt], ["NUMERIC"] = [Decimal, ULong], ["DECIMAL"] = [Decimal, ULong], ["DECFLOAT"] = [Decimal],
        ["REAL"] = [Float], ["DOUBLE PRECISION"] = [Double], ["DOUBLE"] = [Double], ["UUID"] = [Uuid], ["DATE"] = [Date], ["TIME"] = [Time],
        ["TIMESTAMP"] = [Timestamp], ["TIMESTAMP WITH TIME ZONE"] = [TimestampTz],
        ["VARCHAR"] = [KeyText, Char], ["CHARACTER VARYING"] = [KeyText, Char], ["CHAR"] = [KeyText, Char], ["CHARACTER"] = [KeyText, Char],
        ["VARCHAR_IGNORECASE"] = [KeyText], ["CLOB"] = [Text], ["CHARACTER LARGE OBJECT"] = [Text], ["TEXT"] = [Text],
        ["VARBINARY"] = [KeyBytes], ["BINARY VARYING"] = [KeyBytes], ["BINARY"] = [KeyBytes], ["BLOB"] = [Blob], ["BINARY LARGE OBJECT"] = [Blob]
    };

    protected override RelationalTypeMapping? FindMapping(in RelationalTypeMappingInfo info)
    {
        var clr = info.ClrType;
        if (info.StoreTypeName is { } store)
        {
            if (!ByStoreType.TryGetValue(BaseName(store), out var candidates)) return base.FindMapping(info);
            var found = clr == null ? candidates[0] : candidates.FirstOrDefault(m => m.ClrType == clr);
            return found?.WithStoreTypeAndSize(store, info.Size);
        }
        if (clr == null) return base.FindMapping(info);
        if (clr == typeof(string)) return Sized(Text, KeyText, "VARCHAR", info);
        if (clr == typeof(byte[])) return Sized(Blob, KeyBytes, "VARBINARY", info);
        if (clr == typeof(decimal) && (info.Precision ?? info.Scale) != null)
        {
            var (precision, scale) = (info.Precision ?? 18, info.Scale ?? 2);
            return Decimal.WithPrecisionAndScale(precision, scale).WithStoreTypeAndSize($"NUMERIC({precision},{scale})", null);
        }
        if (info.Precision is { } digits)
        {
            if (clr == typeof(DateTime)) return Timestamp.WithStoreTypeAndSize($"TIMESTAMP({digits})", null);
            if (clr == typeof(DateTimeOffset)) return TimestampTz.WithStoreTypeAndSize($"TIMESTAMP({digits}) WITH TIME ZONE", null);
            if (clr == typeof(TimeOnly)) return Time.WithStoreTypeAndSize($"TIME({digits})", null);
        }
        return ByClrType.GetValueOrDefault(clr) ?? base.FindMapping(info);
    }

    private static RelationalTypeMapping Sized(RelationalTypeMapping large, RelationalTypeMapping inline, string name, in RelationalTypeMappingInfo info)
    {
        if (info.Size is { } size and <= MaxInlineLength) return inline.WithStoreTypeAndSize($"{name}({size})", size);
        // Large objects cannot be indexed
        return info.IsKeyOrIndex && info.Size == null ? inline : large;
    }

    // "TIMESTAMP(3) WITH TIME ZONE" -> "TIMESTAMP WITH TIME ZONE"
    private static string BaseName(string store)
    {
        var open = store.IndexOf('(');
        var close = store.IndexOf(')');
        return (open < 0 || close < open ? store : store[..open].TrimEnd() + store[(close + 1)..]).Trim();
    }
}
