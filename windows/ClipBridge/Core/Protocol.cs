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
    /// <summary>On a hello: asks the others to answer with their own hello, so they show as online right away.</summary>
    public bool? Ask { get; init; }
    /// <summary>On a clip: the file name when the clip is a file (PDF and so on) rather than clipboard content.</summary>
    public string? File { get; init; }
    /// <summary>On a large file's clip and on each of its "part" messages: how many parts the file was split into.</summary>
    public int? Parts { get; init; }
    /// <summary>On a "part" message: which part (0-based) its attachment holds.</summary>
    public int? Part { get; init; }
    /// <summary>On a clip: the device ids it is meant for. Missing means every device in the group.</summary>
    public List<string>? To { get; init; }
}

public static class Protocol
{
    public const int MaxData = 14 * 1024 * 1024;
    /// <summary>Files larger than <see cref="MaxData"/> travel in parts of this size, each a separate encrypted attachment.</summary>
    public const int PartSize = 8 * 1024 * 1024;
    /// <summary>Largest file on a private relay server. On the public ntfy.sh, files stay within <see cref="MaxData"/>.</summary>
    public const long MaxFile = 500L * 1024 * 1024;

    public static long MaxFileFor(string server) =>
        string.Equals(server.TrimEnd('/'), Group.DefaultServer, StringComparison.OrdinalIgnoreCase) ? MaxData : MaxFile;

    public static int PartCount(long size) => (int)((size + PartSize - 1) / PartSize);

    public static string PartAad(string id, int part) => $"ClipBridge/v1/part:{id}:{part}";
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

    /// <summary>Validates clip content before it is shown or put on the clipboard. Files (with a name) may have any type.</summary>
    public static void ValidateContent(string mime, byte[] raw, string? fileName = null)
    {
        if (raw.Length == 0 || raw.Length > MaxData) throw new InvalidDataException("크기가 올바르지 않습니다. 최대 14 MiB입니다.");
        if (fileName != null)
        {
            if (CleanFileName(fileName) != fileName || CleanMime(mime) != mime) throw new InvalidDataException("파일 이름이나 형식이 올바르지 않습니다.");
            return;
        }
        if (mime == "text/plain") { _ = new UTF8Encoding(false, true).GetString(raw); return; }
        var (w, h) = mime switch
        {
            "image/png" => PngSize(raw),
            "image/jpeg" => JpegSize(raw),
            _ => throw new InvalidDataException("PNG·JPEG 이미지와 텍스트만 지원합니다."),
        };
        if (w <= 0 || h <= 0 || (long)w * h > MaxPixels) throw new InvalidDataException("이미지 해상도가 너무 큽니다.");
    }

    public static bool IsImage(string mime) => mime is "image/png" or "image/jpeg";

    /// <summary>A safe file name: no folders, no characters Windows or Android refuse, at most 120 characters.</summary>
    public static string CleanFileName(string? name)
    {
        var b = new StringBuilder();
        foreach (char c in Path.GetFileName((name ?? "").Replace('\\', '/')).Trim())
            if (!char.IsControl(c) && "<>:\"/\\|?*".IndexOf(c) < 0) b.Append(c);
        string s = b.ToString().Trim().TrimEnd('.', ' ');
        if (s.Length > 120)
        {
            string ext = Path.GetExtension(s);
            if (ext.Length > 16) ext = "";
            s = s[..(120 - ext.Length)].TrimEnd('.', ' ') + ext;
        }
        return s.Length == 0 || s.Trim('.').Length == 0 ? "파일" : s;
    }

    /// <summary>A plain "type/subtype" content type, or application/octet-stream.</summary>
    public static string CleanMime(string? mime)
    {
        string m = (mime ?? "").Trim().ToLowerInvariant();
        bool ok = m.Length is > 2 and <= 100 && m.Count(c => c == '/') == 1 && m[0] != '/' && m[^1] != '/'
            && m.All(c => char.IsAsciiLetterOrDigit(c) || "/.+-_".IndexOf(c) >= 0);
        return ok ? m : "application/octet-stream";
    }

    /// <summary>Identifies content regardless of who sent it, so a clip that comes back from another device is recognized.
    /// Text ignores line-ending differences and trailing white space.</summary>
    public static string EchoKey(string mime, byte[] data, string? fileName = null)
    {
        if (fileName == null && mime == "text/plain")
            return "t:" + Crypto.Sha(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(data).Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd()));
        return (fileName == null ? "b:" : "f:") + Crypto.Sha(data);
    }

    /// <summary>Recognizes PNG and JPEG data by their signatures.</summary>
    public static string? ImageMime(byte[] raw) =>
        raw.Length > 8 && raw[0] == 137 && raw[1] == 80 && raw[2] == 78 && raw[3] == 71 ? "image/png" :
        raw.Length > 3 && raw[0] == 0xFF && raw[1] == 0xD8 && raw[2] == 0xFF ? "image/jpeg" : null;

    static (int, int) PngSize(byte[] raw)
    {
        if (raw.Length < 24 || !raw.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) throw new InvalidDataException("PNG 파일이 아닙니다.");
        return (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(16, 4)), System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(20, 4)));
    }

    /// <summary>Reads the frame size from the first SOF marker of a JPEG.</summary>
    public static (int Width, int Height) JpegSize(byte[] raw)
    {
        if (raw.Length < 4 || raw[0] != 0xFF || raw[1] != 0xD8) throw new InvalidDataException("JPEG 파일이 아닙니다.");
        int i = 2;
        while (i + 3 < raw.Length)
        {
            if (raw[i] != 0xFF) { i++; continue; }
            byte marker = raw[i + 1];
            if (marker == 0xFF) { i++; continue; }
            if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) { i += 2; continue; }
            if (marker == 0xD9 || marker == 0xDA) break;
            int length = (raw[i + 2] << 8) | raw[i + 3];
            if (length < 2) break;
            bool sof = marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
            if (sof && i + 8 < raw.Length) return ((raw[i + 7] << 8) | raw[i + 8], (raw[i + 5] << 8) | raw[i + 6]);
            i += 2 + length;
        }
        throw new InvalidDataException("JPEG 크기를 읽지 못했습니다.");
    }
}

/// <summary>
/// Clipboard content or a file. A large file is not held in memory: <see cref="DataPath"/> names the file on disk
/// (the file to send, or the received file in a temporary folder) and <see cref="Data"/> is empty.
/// </summary>
/// <param name="To">The devices to send it to; null means every device in the group.</param>
public sealed record Clip(string Id, string From, string FromName, long Time, string Mime, byte[] Data, string? FileName = null, string? DataPath = null, IReadOnlyList<string>? To = null)
{
    public string AsText() => Encoding.UTF8.GetString(Data);
    public bool IsFile => FileName != null;
}
