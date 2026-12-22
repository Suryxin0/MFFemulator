using System.Buffers.Binary;
using System.IO.Compression;
using System.Net.Sockets;
using System.Text;

namespace MFFemulator.Server.Protocol;

internal sealed class ProudWriter
{
    private readonly MemoryStream stream = new();
    public void Raw(ReadOnlySpan<byte> value) => stream.Write(value);
    public void Bool(bool value) => stream.WriteByte(value ? (byte)1 : (byte)0);
    public void I8(int value) => stream.WriteByte(unchecked((byte)(sbyte)value));
    public void U16(int value) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, checked((ushort)value)); Raw(b); }
    public void I16(int value) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteInt16LittleEndian(b, checked((short)value)); Raw(b); }
    public void I32(int value) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, value); Raw(b); }
    public void U32(uint value) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, value); Raw(b); }
    public void I64(long value) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteInt64LittleEndian(b, value); Raw(b); }
    public void U64(ulong value) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(b, value); Raw(b); }
    public void F32(float value) => I32(BitConverter.SingleToInt32Bits(value));
    public void Scalar(int value)
    {
        var negative = value < 0;
        var word = negative ? ~value : value;
        while ((word >> 7) != 0)
        {
            I8((word & 0x7f) | 0x80);
            word >>= 7;
        }
        if ((word & 0x40) != 0)
        {
            I8((word & 0x7f) | 0x80);
            I8(negative ? 0x40 : 0);
        }
        else I8((word & 0x3f) | (negative ? 0x40 : 0));
    }
    public void Bytes(ReadOnlySpan<byte> value) { Scalar(value.Length); Raw(value); }
    public void String(string? value) => Bytes(Encoding.Unicode.GetBytes(value ?? string.Empty));
    public byte[] ToArray() => stream.ToArray();
}

internal sealed class ProudReader(byte[] data)
{
    private int position;
    public int Remaining => data.Length - position;
    public byte[] Raw(int count)
    {
        if (count < 0 || position + count > data.Length) throw new EndOfStreamException();
        var result = data.AsSpan(position, count).ToArray();
        position += count;
        return result;
    }
    public bool Bool() => Raw(1)[0] != 0;
    public int I8() => unchecked((sbyte)Raw(1)[0]);
    public int U16() => BinaryPrimitives.ReadUInt16LittleEndian(Raw(2));
    public int I16() => BinaryPrimitives.ReadInt16LittleEndian(Raw(2));
    public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Raw(4));
    public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Raw(4));
    public long I64() => BinaryPrimitives.ReadInt64LittleEndian(Raw(8));
    public ulong U64() => BinaryPrimitives.ReadUInt64LittleEndian(Raw(8));
    public float F32() => BitConverter.Int32BitsToSingle(I32());
    public int Scalar()
    {
        var value = 0;
        var shift = 0;
        for (var i = 0; i < 10; i++)
        {
            var b = Raw(1)[0];
            if ((b & 0x80) != 0) { value |= (b & 0x7f) << shift; shift += 7; continue; }
            value |= (b & 0x3f) << shift;
            return (b & 0x40) != 0 ? ~value : value;
        }
        throw new InvalidDataException("ProudNet scalar overflow");
    }
    public byte[] Bytes() { var count = Scalar(); return count <= 0 ? [] : Raw(count); }
    public string String()
    {
        var raw = Bytes();
        try { return Encoding.Unicode.GetString(raw); }
        catch { return Encoding.UTF8.GetString(raw); }
    }
}

internal static class ProudFrames
{
    private const int MaxFrameLength = 4 * 1024 * 1024;

    public static byte[] ExpandCompressed(byte[] payload)
    {
        var reader = new ProudReader(payload);
        reader.I8(); // Compression envelope type
        var compressedLength = reader.Scalar();
        var length = reader.Scalar();
        if (compressedLength <= 0 || compressedLength != reader.Remaining || length <= 0 || length > MaxFrameLength)
            throw new InvalidDataException("Invalid ProudNet compression envelope length");

        var offset = payload.Length - compressedLength;
        using var compressed = new MemoryStream(payload, offset, compressedLength, writable: false);
        using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
        var expanded = new byte[length];
        zlib.ReadExactly(expanded);
        if (zlib.ReadByte() != -1) throw new InvalidDataException("ProudNet expanded payload exceeds declared length");
        return expanded;
    }

    public static byte[] Write(ReadOnlySpan<byte> payload)
    {
        var writer = new ProudWriter();
        writer.U16(0x9080);
        writer.Scalar(payload.Length);
        writer.Raw(payload);
        return writer.ToArray();
    }

    public static async Task<byte[]?> ReadAsync(NetworkStream stream, CancellationToken token)
    {
        var header = new byte[2];
        if (!await ReadExactAsync(stream, header, token)) return null;
        var magic = BinaryPrimitives.ReadUInt16LittleEndian(header);
        int length;
        if (magic == 0x0909)
        {
            var len = new byte[4];
            if (!await ReadExactAsync(stream, len, token)) return null;
            length = BinaryPrimitives.ReadInt32LittleEndian(len);
        }
        else if (((magic >> 8) & 0xf0) == 0xa0)
        {
            if (!await ReadExactAsync(stream, new byte[4], token)) return null;
            length = await ReadScalarAsync(stream, token);
        }
        else if (((magic >> 8) & 0xf0) is 0x90 or 0xb0) length = await ReadScalarAsync(stream, token);
        else throw new InvalidDataException($"Unexpected ProudNet frame magic 0x{magic:x4}");
        if (length <= 0 || length > MaxFrameLength) throw new InvalidDataException("Invalid ProudNet frame length");
        var payload = new byte[length];
        return await ReadExactAsync(stream, payload, token) ? payload : null;
    }

    private static async Task<int> ReadScalarAsync(NetworkStream stream, CancellationToken token)
    {
        var value = 0;
        var shift = 0;
        for (var i = 0; i < 10; i++)
        {
            var b = new byte[1];
            if (!await ReadExactAsync(stream, b, token)) throw new EndOfStreamException();
            if ((b[0] & 0x80) != 0) { value |= (b[0] & 0x7f) << shift; shift += 7; continue; }
            value |= (b[0] & 0x3f) << shift;
            return (b[0] & 0x40) != 0 ? ~value : value;
        }
        throw new InvalidDataException("ProudNet scalar overflow");
    }

    private static async Task<bool> ReadExactAsync(NetworkStream stream, Memory<byte> buffer, CancellationToken token)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer[read..], token);
            if (count == 0) return false;
            read += count;
        }
        return true;
    }
}
