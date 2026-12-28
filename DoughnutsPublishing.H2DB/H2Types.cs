using System.Globalization;

namespace DoughnutsPublishing.H2DB;

/// <summary>H2 data types, numbered as in the protocol's type descriptions.</summary>
public enum H2Type
{
    Unknown = -1, Null = 0, Boolean, TinyInt, SmallInt, Integer, BigInt, Numeric, Double, Real, Time, Date, Timestamp,
    VarBinary, VarChar, VarCharIgnoreCase, Blob, Clob, Array, JavaObject = 19, Uuid, Char, Geometry, TimestampWithTimeZone = 24, Enum,
    IntervalYear, IntervalMonth, IntervalDay, IntervalHour, IntervalMinute, IntervalSecond, IntervalYearToMonth,
    IntervalDayToHour, IntervalDayToMinute, IntervalDayToSecond, IntervalHourToMinute, IntervalHourToSecond, IntervalMinuteToSecond,
    Row, Json, TimeWithTimeZone, Binary, DecFloat
}

/// <summary>Type of a column, parameter, array element or row field.</summary>
public sealed class H2TypeInfo
{
    internal H2TypeInfo(H2Type type) => Type = type;

    public H2Type Type { get; }
    /// <summary>Declared length or precision, when the server reports one.</summary>
    public long? Precision { get; internal set; }
    /// <summary>Decimal places, or fractional second digits for time types.</summary>
    public int? Scale { get; internal set; }
    /// <summary>Labels of an ENUM, in ordinal order.</summary>
    public IReadOnlyList<string> EnumValues { get; internal set; } = [];
    /// <summary>Element type of an ARRAY.</summary>
    public H2TypeInfo? ElementType { get; internal set; }
    /// <summary>Fields of a ROW.</summary>
    public IReadOnlyList<(string Name, H2TypeInfo Type)> Fields { get; internal set; } = [];
}

/// <summary>Describes one column of a result.</summary>
public sealed record H2Column(string Name, string? SchemaName, string? TableName, string? ColumnName, H2TypeInfo Type, bool IsIdentity, bool? IsNullable);

/// <summary>Fields covered by an INTERVAL.</summary>
public enum H2IntervalQualifier
{
    Year, Month, Day, Hour, Minute, Second, YearToMonth, DayToHour, DayToMinute, DayToSecond, HourToMinute, HourToSecond, MinuteToSecond
}

/// <summary>
/// A SQL INTERVAL. <see cref="Leading"/> is the value of the first field; <see cref="Remaining"/> holds everything after it in
/// the smallest unit of the qualifier (months, hours, minutes, or nanoseconds when seconds are included).
/// </summary>
public readonly record struct H2Interval(H2IntervalQualifier Qualifier, bool IsNegative, long Leading, long Remaining)
{
    private const long Minute = 60_000_000_000L, Hour = 60 * Minute;

    public static H2Interval FromTimeSpan(TimeSpan value)
    {
        var negative = value < TimeSpan.Zero;
        // Int128 because TimeSpan.MinValue has no positive counterpart
        var ticks = Int128.Abs(value.Ticks);
        return new H2Interval(H2IntervalQualifier.DayToSecond, negative, (long)(ticks / TimeSpan.TicksPerDay), (long)(ticks % TimeSpan.TicksPerDay) * 100);
    }

    /// <summary>Converts a day or time interval. Year and month intervals have no fixed length and throw.</summary>
    public TimeSpan ToTimeSpan()
    {
        Int128 nanos = Qualifier switch
        {
            H2IntervalQualifier.Day => (Int128)Leading * 24 * Hour,
            H2IntervalQualifier.Hour => (Int128)Leading * Hour,
            H2IntervalQualifier.Minute => (Int128)Leading * Minute,
            H2IntervalQualifier.Second or H2IntervalQualifier.MinuteToSecond or H2IntervalQualifier.HourToSecond or H2IntervalQualifier.DayToSecond =>
                (Int128)Leading * LeadingUnit + Remaining,
            H2IntervalQualifier.DayToHour => (Int128)Leading * 24 * Hour + (Int128)Remaining * Hour,
            H2IntervalQualifier.DayToMinute => (Int128)Leading * 24 * Hour + (Int128)Remaining * Minute,
            H2IntervalQualifier.HourToMinute => (Int128)Leading * Hour + (Int128)Remaining * Minute,
            _ => throw new InvalidOperationException($"An INTERVAL {Name(Qualifier)} has no fixed length.")
        };
        if (nanos % 100 != 0) throw new OverflowException("The interval is more precise than TimeSpan's 100 nanoseconds.");
        return new TimeSpan(checked((long)(IsNegative ? -nanos / 100 : nanos / 100)));
    }

    private long LeadingUnit => Qualifier switch
    {
        H2IntervalQualifier.Second => 1_000_000_000L,
        H2IntervalQualifier.MinuteToSecond => Minute,
        H2IntervalQualifier.HourToSecond => Hour,
        _ => 24 * Hour
    };

    internal static string Name(H2IntervalQualifier q) => q switch
    {
        H2IntervalQualifier.YearToMonth => "YEAR TO MONTH",
        H2IntervalQualifier.DayToHour => "DAY TO HOUR",
        H2IntervalQualifier.DayToMinute => "DAY TO MINUTE",
        H2IntervalQualifier.DayToSecond => "DAY TO SECOND",
        H2IntervalQualifier.HourToMinute => "HOUR TO MINUTE",
        H2IntervalQualifier.HourToSecond => "HOUR TO SECOND",
        H2IntervalQualifier.MinuteToSecond => "MINUTE TO SECOND",
        _ => q.ToString().ToUpperInvariant()
    };

    /// <summary>The SQL literal, e.g. <c>INTERVAL '1 02:03:04.5' DAY TO SECOND</c>.</summary>
    public override string ToString()
    {
        string Seconds(long nanos) => H2Text.WithFraction((nanos / 1_000_000_000L).ToString("00", CultureInfo.InvariantCulture), nanos % 1_000_000_000L);
        var r = Remaining;
        var rest = Qualifier switch
        {
            H2IntervalQualifier.Second => H2Text.WithFraction(string.Empty, r),
            H2IntervalQualifier.YearToMonth => $"-{r}",
            H2IntervalQualifier.DayToHour => $" {r:00}",
            H2IntervalQualifier.DayToMinute => $" {r / 60:00}:{r % 60:00}",
            H2IntervalQualifier.HourToMinute => $":{r:00}",
            H2IntervalQualifier.MinuteToSecond => $":{Seconds(r)}",
            H2IntervalQualifier.HourToSecond => $":{r / Minute:00}:{Seconds(r % Minute)}",
            H2IntervalQualifier.DayToSecond => $" {r / Hour:00}:{r % Hour / Minute:00}:{Seconds(r % Minute)}",
            _ => string.Empty
        };
        return $"INTERVAL '{(IsNegative ? "-" : "")}{Leading}{rest}' {Name(Qualifier)}";
    }
}

/// <summary>A TIME WITH TIME ZONE value, for which .NET has no built-in type.</summary>
public readonly record struct H2TimeWithTimeZone(TimeOnly Time, TimeSpan Offset)
{
    public override string ToString() => H2Text.Time(Time.Ticks * 100) + H2Text.Offset((int)Offset.TotalSeconds);
}

/// <summary>Marks a parameter as JSON. A plain string sent to a JSON column would be stored as a JSON string literal instead.</summary>
public readonly record struct H2Json(string Text)
{
    public override string ToString() => Text;
}

internal static class H2Text
{
    public static string WithFraction(string whole, long nanos) =>
        nanos == 0 ? whole : whole + "." + nanos.ToString("000000000", CultureInfo.InvariantCulture).TrimEnd('0');

    public static string Time(long nanos)
    {
        var seconds = nanos / 1_000_000_000L;
        return WithFraction($"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}", nanos % 1_000_000_000L);
    }

    public static string Offset(int seconds)
    {
        var a = Math.Abs(seconds);
        var text = $"{(seconds < 0 ? '-' : '+')}{a / 3600:00}";
        if (a % 3600 != 0) text += $":{a / 60 % 60:00}";
        if (a % 60 != 0) text += $":{a % 60:00}";
        return text;
    }
}
