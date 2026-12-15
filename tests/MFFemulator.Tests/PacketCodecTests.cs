using System.Text.Json;
using MFFemulator.Server.Protocol;

namespace MFFemulator.Tests;

public sealed class PacketCodecTests
{
    private readonly MffPacketCodec codec = new();

    [Theory]
    [InlineData("official-get-version.json")]
    [InlineData("official-get-version-manifest.json")]
    [InlineData("official-get-version-current-manifest.json")]
    public void DecodesOfficial1241VersionResponse(string fixtureName)
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureName)));
        var response = codec.ReadResponse(Convert.FromHexString(
            fixture.RootElement.GetProperty("responseHex").GetString()!), null, true);
        Assert.Equal(fixture.RootElement.GetProperty("responseJson").GetString(), response);
    }

    [Fact]
    public void MatchesIndependentPythonAesAndSnappyVectors()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "codec-vectors.json")));
        var data = fixture.RootElement;
        string Read(string name) => data.GetProperty(name).GetString()!;
        var packet = Convert.FromHexString(Read("requestHex"));
        var frame = codec.ReadFrame(packet);
        var request = codec.ReadRequest(frame, Read("packetKey"));
        Assert.Equal(Read("sessionToken"), frame.SessionToken);
        Assert.Equal(165, frame.RandomByte);
        Assert.Equal("Login", request.Operation);
        Assert.Equal(Read("requestPlaintext"), request.Plaintext);
        Assert.Equal(packet, codec.WriteRequest(request.Plaintext, Read("packetKey"), frame.SessionToken, frame.RandomByte));
        Assert.Equal(Read("responseJson"), codec.ReadResponse(
            Convert.FromHexString(Read("plainResponseHex")), Read("packetKey"), false));
        Assert.Equal(Read("responseJson"), codec.ReadResponse(
            Convert.FromHexString(Read("compressedResponseHex")), Read("packetKey"), true));
        Assert.Equal(Convert.FromHexString(Read("plainResponseHex")),
            codec.WriteResponse(Read("responseJson"), Read("packetKey"), false));
    }

    [Theory]
    [InlineData("")]
    [InlineData("00112233445566778899aa")]
    [InlineData("00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff")]
    public void AcceptsVariableLengthHeadersAndPreservesUtf8(string token)
    {
        var packet = codec.WriteRequest("CheckAccount?name=测试", null, token, 255);
        var frame = codec.ReadFrame(packet);
        Assert.Equal(string.IsNullOrEmpty(token) ? MffPacketCodec.EmptySessionToken : token, frame.SessionToken);
        Assert.Equal("CheckAccount?name=测试", codec.ReadRequest(frame, null).Plaintext);
        var json = "{\"desc\":\"测试\"}";
        Assert.Equal(json, codec.ReadResponse(codec.WriteResponse(json, null, true), null, true));
        Assert.Throws<InvalidDataException>(() => codec.ReadFrame(packet[..^1]));
    }
}
