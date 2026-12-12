using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ClipBridge;

public sealed record JoinRequest(string Nonce, string DeviceId, string Name, string Platform, string Sas, byte[] WrapKey);

public static class PairCode
{
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    public const int Length = 4;
    public const int Iterations = 100_000;

    public static string Generate()
    {
        var b = new StringBuilder(Length);
        for (int i = 0; i < Length; i++) b.Append(Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]);
        return b.ToString();
    }

    public static string Display(string code) => code;

    public static string? Normalize(string input)
    {
        var b = new StringBuilder();
        foreach (char raw in input.ToUpperInvariant())
        {
            char c = raw switch { 'O' => '0', 'I' => '1', 'L' => '1', _ => raw };
            if (c == '-' || c == ' ') continue;
            if (Alphabet.IndexOf(c) < 0) return null;
            b.Append(c);
        }
        return b.Length == Length ? b.ToString() : null;
    }

    public static (string Topic, byte[] Key) Derive(string code)
    {
        byte[] p = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(code), Encoding.UTF8.GetBytes("ClipBridge/v1/pair"), Iterations, HashAlgorithmName.SHA256, 64);
        return ("cb1p-" + Crypto.B64(p[..18]), p[32..]);
    }

    public static string Sas(byte[] shared) => (BinaryPrimitives.ReadUInt32BigEndian(Crypto.Hkdf(shared, "ClipBridge/v1/sas").AsSpan(0, 4)) % 10000).ToString("D4");
}

/// <summary>Inviting side: shows a code, receives join requests and sends the group secret once the user approves.</summary>
public sealed class PairInvite : IAsyncDisposable
{
    readonly IRelay relay;
    readonly DeviceState state;
    readonly string server, topic;
    readonly byte[] key;
    readonly CancellationTokenSource stop = new();
    readonly HashSet<string> handled = new();
    Task? loop;
    public string Code { get; }
    public DateTime Expires { get; } = DateTime.UtcNow.AddMinutes(10);
    public event Action<JoinRequest>? Requested;
    public event Action<string>? Failed;

    public PairInvite(IRelay relay, DeviceState state)
    {
        this.relay = relay;
        this.state = state;
        server = state.Group.Server;
        Code = PairCode.Generate();
        (topic, key) = PairCode.Derive(Code);
    }

    public void Start()
    {
        stop.CancelAfter(Expires - DateTime.UtcNow);
        loop = Task.Run(async () =>
        {
            string since = "1m";
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await relay.Subscribe(server, topic, since, async ev =>
                    {
                        Message m;
                        try { m = Protocol.Decode(ev.Message, key, Protocol.PairAad); } catch { since = ev.Id; return; }
                        if (m.Type != "join" || m.Nonce == null || m.Pub == null || m.From == null || !handled.Add(m.Nonce)) { since = ev.Id; return; }
                        using var mine = Crypto.NewKey();
                        byte[] shared = Crypto.Agree(mine, m.Pub);
                        try
                        {
                            await relay.Publish(server, topic, Protocol.Encode(new Message { Type = "offer", Nonce = m.Nonce, Pub = Crypto.Public(mine) }, key, Protocol.PairAad), null, stop.Token);
                            Requested?.Invoke(new JoinRequest(m.Nonce, m.From, Crypto.CleanName(m.Name, "새 기기"), m.Platform ?? "", PairCode.Sas(shared), Crypto.Hkdf(shared, "ClipBridge/v1/wrap")));
                            since = ev.Id;
                        }
                        catch
                        {
                            // The answer did not go out: forget this request and do not move past it,
                            // so it is read and answered again once the connection comes back.
                            handled.Remove(m.Nonce);
                            throw;
                        }
                        finally { CryptographicOperations.ZeroMemory(shared); }
                    }, stop.Token);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                catch (Exception e) { Failed?.Invoke(e.Message); }
                try { await Task.Delay(2000, stop.Token); } catch { return; }
            }
        });
    }

    public async Task Approve(JoinRequest request, CancellationToken cancellation)
    {
        string box = Crypto.B64(Crypto.Seal(request.WrapKey, JsonSerializer.SerializeToUtf8Bytes(state.Group, Protocol.Json), "ClipBridge/v1/welcome"));
        await relay.Publish(server, topic, Protocol.Encode(new Message { Type = "welcome", Nonce = request.Nonce, Box = box }, key, Protocol.PairAad), null, cancellation);
    }

    public Task Reject(JoinRequest request, CancellationToken cancellation) =>
        relay.Publish(server, topic, Protocol.Encode(new Message { Type = "reject", Nonce = request.Nonce }, key, Protocol.PairAad), null, cancellation);

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        if (loop != null) try { await loop; } catch { }
        stop.Dispose();
    }
}

/// <summary>Joining side: sends a join request and waits for the inviting device's approval.</summary>
public static class PairJoin
{
    public static async Task<Group> Join(IRelay relay, string server, string code, DeviceState state, Action<string> showSas, CancellationToken cancellation)
    {
        server = Group.CheckServer(server);
        string normalized = PairCode.Normalize(code) ?? throw new InvalidDataException("코드는 4자리 영문·숫자입니다.");
        var (topic, key) = PairCode.Derive(normalized);
        string nonce = Crypto.B64(Crypto.Random(16));
        using var mine = Crypto.NewKey();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        // As long as a code is valid, so a slow approval on the other device still gets through.
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var result = new TaskCompletionSource<Group>(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[]? wrap = null;
        string since = "1m";

        var listening = Task.Run(async () =>
        {
            while (!timeout.IsCancellationRequested && !result.Task.IsCompleted)
            {
                try
                {
                    await relay.Subscribe(server, topic, since, ev =>
                    {
                        since = ev.Id;
                        Message m;
                        try { m = Protocol.Decode(ev.Message, key, Protocol.PairAad); } catch { return Task.CompletedTask; }
                        if (m.Nonce != nonce) return Task.CompletedTask;
                        if (m.Type == "offer" && m.Pub != null && wrap == null)
                        {
                            byte[] shared = Crypto.Agree(mine, m.Pub);
                            wrap = Crypto.Hkdf(shared, "ClipBridge/v1/wrap");
                            showSas(PairCode.Sas(shared));
                            CryptographicOperations.ZeroMemory(shared);
                        }
                        else if (m.Type == "welcome" && m.Box != null && wrap != null)
                        {
                            try
                            {
                                var group = JsonSerializer.Deserialize<Group>(Crypto.Open(wrap, Crypto.FromB64(m.Box), "ClipBridge/v1/welcome"), Protocol.Json) ?? throw new InvalidDataException();
                                group.Validate();
                                result.TrySetResult(group);
                            }
                            catch (Exception e) { result.TrySetException(new InvalidDataException("연결 정보를 해독하지 못했습니다.", e)); }
                        }
                        else if (m.Type == "reject") result.TrySetException(new UnauthorizedAccessException("상대 기기에서 연결을 거절했습니다."));
                        return Task.CompletedTask;
                    }, timeout.Token);
                }
                catch (OperationCanceledException) { return; }
                catch { await Task.Delay(1000); }
            }
        });

        await Task.Delay(300, timeout.Token); // Let the subscription open before the request goes out.
        await relay.Publish(server, topic, Protocol.Encode(new Message
        {
            Type = "join", Nonce = nonce, From = state.DeviceId, Name = state.Name, Platform = "windows", Pub = Crypto.Public(mine),
        }, key, Protocol.PairAad), null, timeout.Token);

        try { return await result.Task.WaitAsync(timeout.Token); }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new TimeoutException(wrap == null ? "코드에 해당하는 기기를 찾지 못했습니다. 코드와 상대 기기의 ‘기기 추가’ 화면을 확인해 주세요." : "상대 기기에서 허용하지 않았습니다.");
        }
        finally
        {
            timeout.Cancel();
            try { await listening; } catch { }
        }
    }
}
