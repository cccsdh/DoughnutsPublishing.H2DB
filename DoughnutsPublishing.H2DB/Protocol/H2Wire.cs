using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace DoughnutsPublishing.H2DB.Protocol;

/// <summary>Collects one request in memory so it reaches the server in as few packets as possible.</summary>
internal sealed class H2Writer(Stream stream)
{
    private readonly ArrayBufferWriter<byte> _buffer = new(1024);

    public int Pending => _buffer.WrittenCount;

    public void Byte(int value) { _buffer.GetSpan(1)[0] = (byte)value; _buffer.Advance(1); }
    public void Bool(bool value) => Byte(value ? 1 : 0);
    public void Int16(short value) { BinaryPrimitives.WriteInt16BigEndian(_buffer.GetSpan(2), value); _buffer.Advance(2); }
    public void Int32(int value) { BinaryPrimitives.WriteInt32BigEndian(_buffer.GetSpan(4), value); _buffer.Advance(4); }
    public void Int64(long value) { BinaryPrimitives.WriteInt64BigEndian(_buffer.GetSpan(8), value); _buffer.Advance(8); }
    public void Double(double value) => Int64(BitConverter.DoubleToInt64Bits(value));
    public void Single(float value) => Int32(BitConverter.SingleToInt32Bits(value));
    public void Raw(ReadOnlySpan<byte> value) => _buffer.Write(value);

    /// <summary>Length in UTF-16 code units, then UTF-16BE; -1 for null.</summary>
    public void String(string? value)
    {
        if (value == null) { Int32(-1); return; }
        Int32(value.Length);
        var span = _buffer.GetSpan(value.Length * 2);
        // Written unit by unit: an Encoding would replace unpaired surrogates and change the text
        for (var i = 0; i < value.Length; i++) BinaryPrimitives.WriteUInt16BigEndian(span[(i * 2)..], value[i]);
        _buffer.Advance(value.Length * 2);
    }

    public void Bytes(byte[]? value)
    {
        if (value == null) { Int32(-1); return; }
        Int32(value.Length);
        Raw(value);
    }

    /// <summary>H2's inline CLOB encoding: UTF-8-like, but continuation bytes carry no marker bits.</summary>
    public void ClobChars(string value)
    {
        foreach (var c in value)
        {
            if (c < 0x80) Byte(c);
            else if (c < 0x800) { Byte(0xC0 | (c >> 6)); Byte(c & 0x3F); }
            else { Byte(0xE0 | (c >> 12)); Byte((c >> 6) & 0x3F); Byte(c & 0x3F); }
        }
    }

    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        if (_buffer.WrittenCount == 0) return;
        await stream.WriteAsync(_buffer.WrittenMemory, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        _buffer.ResetWrittenCount();
    }

    /// <summary>Drops a request that could not be encoded, so half of it is never sent.</summary>
    public void Rewind(int length)
    {
        var keep = _buffer.WrittenSpan[..length].ToArray();
        _buffer.ResetWrittenCount();
        _buffer.Write(keep);
    }
}

/// <summary>Buffered big-endian reader. Every read completes synchronously when the data has already arrived.</summary>
internal sealed class H2Reader(Stream stream)
{
    // Guards against allocating gigabytes for a corrupt or non-H2 stream
    private const int GrowStep = 1 << 20;

    private byte[] _buffer = new byte[32 * 1024];
    private int _pos;
    private int _end;

    /// <summary>Cancelled only to abandon the connection; a partly read reply cannot be resumed.</summary>
    public CancellationToken Abort { get; set; }

    private async ValueTask FillAsync(int count)
    {
        if (_buffer.Length < count) Array.Resize(ref _buffer, count);
        if (_buffer.Length - _pos < count)
        {
            Buffer.BlockCopy(_buffer, _pos, _buffer, 0, _end - _pos);
            _end -= _pos;
            _pos = 0;
        }
        while (_end - _pos < count)
        {
            var n = await stream.ReadAsync(_buffer.AsMemory(_end), Abort).ConfigureAwait(false);
            if (n == 0) throw new EndOfStreamException("The H2 server closed the connection.");
            _end += n;
        }
    }

    private ValueTask EnsureAsync(int count) => _end - _pos >= count ? ValueTask.CompletedTask : FillAsync(count);

    public async ValueTask<byte> ByteAsync()
    {
        await EnsureAsync(1).ConfigureAwait(false);
        return _buffer[_pos++];
    }

    public async ValueTask<bool> BoolAsync() => await ByteAsync().ConfigureAwait(false) != 0;

    public async ValueTask<short> Int16Async()
    {
        await EnsureAsync(2).ConfigureAwait(false);
        var v = BinaryPrimitives.ReadInt16BigEndian(_buffer.AsSpan(_pos));
        _pos += 2;
        return v;
    }

    public async ValueTask<int> Int32Async()
    {
        await EnsureAsync(4).ConfigureAwait(false);
        var v = BinaryPrimitives.ReadInt32BigEndian(_buffer.AsSpan(_pos));
        _pos += 4;
        return v;
    }

    public async ValueTask<long> Int64Async()
    {
        await EnsureAsync(8).ConfigureAwait(false);
        var v = BinaryPrimitives.ReadInt64BigEndian(_buffer.AsSpan(_pos));
        _pos += 8;
        return v;
    }

    public async ValueTask<double> DoubleAsync() => BitConverter.Int64BitsToDouble(await Int64Async().ConfigureAwait(false));
    public async ValueTask<float> SingleAsync() => BitConverter.Int32BitsToSingle(await Int32Async().ConfigureAwait(false));

    public async ValueTask<string?> StringAsync()
    {
        var length = await Int32Async().ConfigureAwait(false);
        if (length == -1) return null;
        CheckLength(length);
        var bytes = await RawAsync(checked(length * 2)).ConfigureAwait(false);
        return string.Create(length, bytes, static (chars, source) =>
        {
            for (var i = 0; i < chars.Length; i++) chars[i] = (char)BinaryPrimitives.ReadUInt16BigEndian(source.AsSpan(i * 2));
        });
    }

    public async ValueTask<byte[]?> BytesAsync()
    {
        var length = await Int32Async().ConfigureAwait(false);
        if (length == -1) return null;
        CheckLength(length);
        return await RawAsync(length).ConfigureAwait(false);
    }

    public async ValueTask<byte[]> RawAsync(int length)
    {
        var result = new byte[Math.Min(length, GrowStep)];
        var done = 0;
        while (done < length)
        {
            if (done == result.Length) Array.Resize(ref result, (int)Math.Min(length, (long)result.Length * 2));
            await EnsureAsync(1).ConfigureAwait(false);
            var n = Math.Min(_end - _pos, result.Length - done);
            Buffer.BlockCopy(_buffer, _pos, result, done, n);
            _pos += n;
            done += n;
        }
        return result;
    }

    public async ValueTask<string> ClobCharsAsync(long length)
    {
        CheckLength(length);
        var sb = new StringBuilder((int)Math.Min(length, GrowStep));
        for (long i = 0; i < length; i++)
        {
            int b = await ByteAsync().ConfigureAwait(false);
            if (b < 0x80) sb.Append((char)b);
            else if (b < 0xE0) sb.Append((char)(((b & 0x1F) << 6) | (await ByteAsync().ConfigureAwait(false) & 0x3F)));
            else
            {
                var second = await ByteAsync().ConfigureAwait(false) & 0x3F;
                sb.Append((char)(((b & 0x0F) << 12) | (second << 6) | (await ByteAsync().ConfigureAwait(false) & 0x3F)));
            }
        }
        return sb.ToString();
    }

    public static void CheckLength(long length)
    {
        if (length is < 0 or > int.MaxValue / 2) throw new H2ProtocolException($"Unsupported value length {length} received from the server.");
    }
}
