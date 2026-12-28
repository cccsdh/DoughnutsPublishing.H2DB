using System.Globalization;
using System.Numerics;

namespace DoughnutsPublishing.H2DB.Protocol;

// H2 can hold values .NET's types cannot (40-digit numbers, nanoseconds, year -5000). Such values stay in wire form until
// asked for, so converting never rounds silently: ToClr throws, ToString is always exact.
internal interface IRawValue
{
    object ToClr();
}

internal sealed record RawNumeric(string Text) : IRawValue
{
    private static readonly BigInteger MaxUnscaled = (BigInteger.One << 96) - 1;

    public object ToClr()
    {
        if (TryToDecimal(Text, out var value)) return value;
        throw new OverflowException($"{Text} cannot be represented exactly as a .NET decimal. Read it with GetString.");
    }

    public static bool TryToDecimal(string text, out decimal value)
    {
        value = 0;
        var e = text.AsSpan().IndexOfAny('e', 'E');
        var mantissa = e < 0 ? text : text[..e];
        var exponent = 0;
        if (e >= 0 && !int.TryParse(text.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent)) return false;
        var dot = mantissa.IndexOf('.');
        long scale = (dot < 0 ? 0 : mantissa.Length - dot - 1) - (long)exponent;
        if (!BigInteger.TryParse(mantissa.Replace(".", ""), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var unscaled)) return false;
        if (unscaled.IsZero) { value = new decimal(0, 0, 0, false, (byte)Math.Clamp(scale, 0, 28)); return true; }

        if (scale < -28) return false;
        if (scale < 0) { unscaled *= BigInteger.Pow(10, (int)-scale); scale = 0; }
        // Trailing zeros may be dropped to make the number fit; significant digits may not
        while (scale > 0 && (scale > 28 || BigInteger.Abs(unscaled) > MaxUnscaled))
        {
            unscaled = BigInteger.DivRem(unscaled, 10, out var remainder);
            if (!remainder.IsZero) return false;
            scale--;
        }
        if (BigInteger.Abs(unscaled) > MaxUnscaled) return false;
        value = (decimal)unscaled;
        var bits = decimal.GetBits(value);
        value = new decimal(bits[0], bits[1], bits[2], unscaled.Sign < 0, (byte)scale);
        return true;
    }

    public override string ToString() => Text;
}

internal sealed record RawDate(long DateValue) : IRawValue
{
    public static long Pack(int year, int month, int day) => ((long)year << 9) | (uint)(month << 5) | (uint)day;

    public DateOnly ToDate()
    {
        var year = DateValue >> 9;
        if (year is < 1 or > 9999) throw new OverflowException($"The date {this} is outside the range of .NET dates. Read it with GetString.");
        return new DateOnly((int)year, (int)(DateValue >> 5) & 15, (int)DateValue & 31);
    }

    public object ToClr() => ToDate();

    public override string ToString()
    {
        var year = DateValue >> 9;
        return $"{(year < 0 ? "-" : "")}{Math.Abs(year):0000}-{(DateValue >> 5) & 15:00}-{DateValue & 31:00}";
    }
}

internal sealed record RawTime(long Nanos, int? OffsetSeconds) : IRawValue
{
    public static long ToTicks(long nanos, object source) => nanos % 100 == 0
        ? nanos / 100
        : throw new OverflowException($"{source} is more precise than .NET's 100 nanoseconds. Read it with GetString.");

    public object ToClr()
    {
        var time = new TimeOnly(ToTicks(Nanos, this));
        return OffsetSeconds is { } offset ? new H2TimeWithTimeZone(time, TimeSpan.FromSeconds(offset)) : time;
    }

    public override string ToString() => H2Text.Time(Nanos) + (OffsetSeconds is { } o ? H2Text.Offset(o) : "");
}

internal sealed record RawTimestamp(long DateValue, long Nanos, int? OffsetSeconds) : IRawValue
{
    public object ToClr()
    {
        var local = new RawDate(DateValue).ToDate().ToDateTime(TimeOnly.MinValue).AddTicks(RawTime.ToTicks(Nanos, this));
        if (OffsetSeconds is not { } offset) return local;
        try
        {
            return new DateTimeOffset(local, TimeSpan.FromSeconds(offset));
        }
        catch (ArgumentException)
        {
            throw new OverflowException($"{this} cannot be represented as a DateTimeOffset. Read it with GetString.");
        }
    }

    public override string ToString() => $"{new RawDate(DateValue)} {H2Text.Time(Nanos)}{(OffsetSeconds is { } o ? H2Text.Offset(o) : "")}";
}

/// <summary>A large object kept on the server; its content is fetched when its row becomes current.</summary>
internal sealed record RawLobReference(bool IsClob, long LobId, byte[]? Mac, long ByteLength);

internal sealed record RawArray(object?[] Items) : IRawValue
{
    public object ToClr() => Array.ConvertAll(Items, H2ValueCodec.ToClr)!;
    public override string ToString() => "[" + string.Join(", ", Items.Select(i => H2ValueCodec.ToText(i) ?? "null")) + "]";
}
