using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClipBridge;

/// <summary>Cryptographic building blocks shared with the Android app. See docs/PROTOCOL.md.</summary>
public static class Crypto
{
    static readonly byte[] Salt = Encoding.UTF8.GetBytes("ClipBridge/v1");

    public static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static byte[] FromB64(string s)
    {
        if (s.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))) throw new FormatException("base64url 형식 오류");
        return Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/').PadRight((s.Length + 3) / 4 * 4, '='));
    }
    public static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);
    public static string Sha(byte[] data) => B64(SHA256.HashData(data));
    public static byte[] Random(int n) => RandomNumberGenerator.GetBytes(n);

    public static byte[] Hkdf(byte[] ikm, string info) => HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, Salt, Utf8(info));

    public static byte[] Seal(byte[] key, byte[] plain, string aad)
    {
        byte[] packet = new byte[plain.Length + 29];
        packet[0] = 1;
        RandomNumberGenerator.Fill(packet.AsSpan(1, 12));
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(packet.AsSpan(1, 12), plain, packet.AsSpan(13, plain.Length), packet.AsSpan(13 + plain.Length, 16), Utf8(aad));
        return packet;
    }

    public static byte[] Open(byte[] key, byte[] packet, string aad)
    {
        if (packet.Length < 29 || packet[0] != 1) throw new CryptographicException("암호화 형식 오류");
        byte[] plain = new byte[packet.Length - 29];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(packet.AsSpan(1, 12), packet.AsSpan(13, plain.Length), packet.AsSpan(13 + plain.Length, 16), plain, Utf8(aad));
        return plain;
    }

    public static ECDiffieHellman NewKey() => ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    public static string Public(ECDiffieHellman key) => B64(key.ExportSubjectPublicKeyInfo());

    static readonly byte[] P256Prefix = Convert.FromHexString("3059301306072A8648CE3D020106082A8648CE3D03010703420004");

    public static byte[] Agree(ECDiffieHellman mine, string peerPublic)
    {
        byte[] spki = FromB64(peerPublic);
        if (spki.Length != 91 || !spki.AsSpan(0, P256Prefix.Length).SequenceEqual(P256Prefix)) throw new CryptographicException("P-256 공개키 형식 오류");
        using var other = ECDiffieHellman.Create();
        other.ImportSubjectPublicKeyInfo(spki, out _);
        return mine.DeriveRawSecretAgreement(other.PublicKey);
    }

    public static string CleanName(string? name, string fallback)
    {
        var b = new StringBuilder();
        foreach (char c in (name ?? "").Trim()) if (!char.IsControl(c) && b.Length < 40) b.Append(c);
        return b.Length == 0 ? fallback : b.ToString();
    }

    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

/// <summary>Group membership secret. Everything else is derived from <see cref="Root"/>.</summary>
public sealed record Group(int V, string Server, string Root)
{
    public const string DefaultServer = "https://ntfy.sh";
    public static Group Create(string server = DefaultServer) => new(1, server, Crypto.B64(Crypto.Random(32)));
    [JsonIgnore] public string Topic => "cb1-" + Crypto.B64(Crypto.Hkdf(Crypto.FromB64(Root), "ClipBridge/v1/topic")[..24]);
    [JsonIgnore] public byte[] EncKey => Crypto.Hkdf(Crypto.FromB64(Root), "ClipBridge/v1/enc");

    public void Validate()
    {
        if (V != 1 || Crypto.FromB64(Root).Length != 32) throw new InvalidDataException("그룹 정보가 올바르지 않습니다.");
        CheckServer(Server);
    }

    public static string CheckServer(string server)
    {
        if (!Uri.TryCreate(server.Trim().TrimEnd('/'), UriKind.Absolute, out var u) || u.Scheme != "https" || u.UserInfo != "" || u.Query != "" || u.Fragment != "" || u.AbsolutePath != "/")
            throw new InvalidDataException("서버 주소는 https://로 시작하는 주소여야 합니다.");
        return u.GetLeftPart(UriPartial.Authority);
    }
}

/// <summary>A message on the group or pairing topic. Unused fields stay null.</summary>
public sealed record Message
{
    public string Type { get; init; } = "";
    public string? Id { get; init; }
    public string? From { get; init; }
    public string? Name { get; init; }
    public string? Platform { get; init; }
    public string? Pub { get; init; }
    public long Time { get; init; }
    public string? Mime { get; init; }
    public long Size { get; init; }
    public string? Sha { get; init; }
    public string? Text { get; init; }
    public bool? Blob { get; init; }
    public string? Eph { get; init; }
    public Dictionary<string, string>? Keys { get; init; }
    public List<string>? Removed { get; init; }
    public string? Nonce { get; init; }
    public string? Box { get; init; }
}

public static class Protocol
{
    public const int MaxData = 14 * 1024 * 1024;
    public const int MaxInlineText = 2048;
    public const int MaxPixels = 50_000_000;
    public const string MsgAad = "ClipBridge/v1/msg";
    public const string PairAad = "ClipBridge/v1/pair";

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Encode(Message m, byte[] key, string aad) => Crypto.B64(Crypto.Seal(key, JsonSerializer.SerializeToUtf8Bytes(m, Json), aad));

    public static Message Decode(string text, byte[] key, string aad)
    {
        if (text.Length > 8192) throw new InvalidDataException("메시지가 너무 큽니다.");
        return JsonSerializer.Deserialize<Message>(Crypto.Open(key, Crypto.FromB64(text.Trim()), aad), Json) ?? throw new InvalidDataException();
    }

    public static string BlobAad(string id) => "ClipBridge/v1/blob:" + id;

    /// <summary>Validates clip content before it is shown or put on the clipboard.</summary>
    public static void ValidateContent(string mime, byte[] raw)
    {
        if (raw.Length == 0 || raw.Length > MaxData) throw new InvalidDataException("크기가 올바르지 않습니다. 최대 14 MiB입니다.");
        if (mime == "text/plain") { _ = new UTF8Encoding(false, true).GetString(raw); return; }
        if (mime != "image/png") throw new InvalidDataException("PNG 이미지와 텍스트만 지원합니다.");
        if (raw.Length < 24 || !raw.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) throw new InvalidDataException("PNG 파일이 아닙니다.");
        int w = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(16, 4));
        int h = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(20, 4));
        if (w <= 0 || h <= 0 || (long)w * h > MaxPixels) throw new InvalidDataException("이미지 해상도가 너무 큽니다.");
    }
}

/// <summary>Clip content after decryption.</summary>
public sealed record Clip(string Id, string From, string FromName, long Time, string Mime, byte[] Data)
{
    public string AsText() => Encoding.UTF8.GetString(Data);
}
