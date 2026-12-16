using System.Security.Cryptography;
using System.Text;
using Snappier;

namespace MFFemulator.Server.Protocol;

public sealed record MffRequestFrame(string SessionToken, byte RandomByte, byte[] EncryptedBody);

public sealed record MffRequest(string Operation, string Plaintext)
{
    public IReadOnlyDictionary<string, string> GetParameters()
    {
        var delimiter = Plaintext.IndexOfAny(['?', '&']);
        if (delimiter < 0) return new Dictionary<string, string>();
        // This is the game's plaintext parameter string, not an HTML form.
        // Keep literal '+' in Base64 heroes/cKey, while decoding percent escapes.
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in Plaintext[(delimiter + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            if (equals < 0) values[Uri.UnescapeDataString(part)] = "";
            else values[Uri.UnescapeDataString(part[..equals])] = Uri.UnescapeDataString(part[(equals + 1)..]);
        }
        return values;
    }
}

public sealed class MffPacketCodec
{
    public const string EmptySessionToken = "0000000000000000000000";
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private static readonly Encoding StrictAscii = Encoding.GetEncoding(
        "us-ascii", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    private static readonly byte[] BootstrapKey = Encoding.ASCII.GetBytes("!YJKLNGD!YJKLNGD");

    public MffRequestFrame ReadFrame(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 32 || packet.Length % 16 != 0)
        {
            throw new InvalidDataException("请求包长度无效。");
        }

        // CBC's first plaintext block contains the body length. It determines the
        // variable header boundary directly, without decrypting every possible prefix.
        using var aes = Aes.Create();
        aes.Key = BootstrapKey;
        var prefix = aes.DecryptCbc(packet[..16], BootstrapKey, PaddingMode.None);
        var bodySize = (prefix[1] << 16) | (prefix[2] << 8) | prefix[3];
        var headerSize = packet.Length - bodySize;
        if (prefix[0] != 0xff || bodySize < 16 || bodySize % 16 != 0 || headerSize < 16)
        {
            throw new InvalidDataException("请求包头或正文长度无效。");
        }
        var header = Decrypt(packet[..headerSize], BootstrapKey);
        if (header.Length < 5) throw new InvalidDataException("请求包头字段不完整。");
        return new MffRequestFrame(
            StrictAscii.GetString(header.AsSpan(5)), header[4], packet[headerSize..].ToArray());
    }

    public MffRequest ReadRequest(MffRequestFrame frame, string? packetKey)
    {
        var key = packetKey is null ? BootstrapKey : StrictAscii.GetBytes(packetKey);
        var plaintext = StrictUtf8.GetString(Decrypt(frame.EncryptedBody, key));
        var delimiter = plaintext.IndexOfAny(['?', '&']);
        var operation = delimiter < 0 ? plaintext : plaintext[..delimiter];
        if (operation.Length == 0) throw new InvalidDataException("请求缺少操作名称。");
        return new MffRequest(operation, plaintext);
    }

    public byte[] WriteRequest(string plaintext, string? packetKey, string sessionToken, byte randomByte = 0)
    {
        var body = Encrypt(StrictUtf8.GetBytes(plaintext),
            packetKey is null ? BootstrapKey : StrictAscii.GetBytes(packetKey));
        if (body.Length > 0xffffff) throw new InvalidDataException("正文超出三字节长度范围。");
        var token = StrictAscii.GetBytes(string.IsNullOrEmpty(sessionToken) ? EmptySessionToken : sessionToken);
        var header = new byte[5 + token.Length];
        header[0] = 0xff;
        header[1] = (byte)(body.Length >> 16);
        header[2] = (byte)(body.Length >> 8);
        header[3] = (byte)body.Length;
        header[4] = randomByte;
        token.CopyTo(header, 5);
        return [.. Encrypt(header, BootstrapKey), .. body];
    }

    public byte[] WriteResponse(string json, string? packetKey, bool compressed)
    {
        var raw = StrictUtf8.GetBytes(json);
        if (compressed) raw = Snappy.CompressToArray(raw);
        return Encrypt(raw, packetKey is null ? BootstrapKey : StrictAscii.GetBytes(packetKey));
    }

    public string ReadResponse(ReadOnlySpan<byte> ciphertext, string? packetKey, bool compressed)
    {
        var raw = Decrypt(ciphertext, packetKey is null ? BootstrapKey : StrictAscii.GetBytes(packetKey));
        if (compressed) raw = Snappy.DecompressToArray(raw);
        return StrictUtf8.GetString(raw);
    }

    private static byte[] Encrypt(ReadOnlySpan<byte> plaintext, byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc(plaintext, key, PaddingMode.PKCS7);
    }

    private static byte[] Decrypt(ReadOnlySpan<byte> ciphertext, byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.DecryptCbc(ciphertext, key, PaddingMode.PKCS7);
    }
}
