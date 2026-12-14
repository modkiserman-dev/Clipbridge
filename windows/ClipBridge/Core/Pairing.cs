using System.Buffers.Binary;
using System.Diagnostics;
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

/// <summary>
/// Reads a pairing topic in two ways at once: a live stream, and a short request every few seconds.
/// Some networks (mobile data in particular) can leave a long-lived stream open without passing anything through;
/// the short requests still get the answer across. Every message is handed to the handler once, one at a time;
/// a message whose handling throws is offered again by the next read.
/// </summary>
public static class PairWatch
{
    /// <summary>Wait before the first short read, then between reads. ntfy.sh refills a visitor's request budget at one per 5 seconds.</summary>
    public static TimeSpan FirstPoll = TimeSpan.FromSeconds(2), PollEvery = TimeSpan.FromSeconds(6);

    public static async Task Listen(IRelay relay, string server, string topic, Func<RelayEvent, Task> onEvent, Action<Exception>? onError, CancellationToken cancellation)
    {
        var started = Stopwatch.StartNew();
        // Everything since pairing began, plus a minute. Counted on a timer rather than the clock, so a wrong
        // clock does not matter, and a connection that comes back late still reads the answers it missed.
        string Since() => $"{(long)started.Elapsed.TotalSeconds + 60}s";
        using var gate = new SemaphoreSlim(1, 1);
        var done = new HashSet<string>();

        async Task Take(RelayEvent ev)
        {
            await gate.WaitAsync(cancellation);
            try
            {
                if (done.Contains(ev.Id)) return;
                await onEvent(ev);
                done.Add(ev.Id);
            }
            finally { gate.Release(); }
        }

        async Task Stream()
        {
            while (!cancellation.IsCancellationRequested)
            {
                try { await relay.Subscribe(server, topic, Since(), Take, cancellation); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
                catch (OperationCanceledException) { } // The stream went silent: open it again.
                catch (Exception e) { onError?.Invoke(e); }
                try { await Task.Delay(2000, cancellation); } catch (OperationCanceledException) { return; }
            }
        }

        async Task Poll()
        {
            try { await Task.Delay(FirstPoll, cancellation); } catch (OperationCanceledException) { return; }
            while (!cancellation.IsCancellationRequested)
            {
                try { foreach (var ev in await relay.Poll(server, topic, Since(), cancellation)) await Take(ev); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
                catch (OperationCanceledException) { }
                catch (Exception e) { onError?.Invoke(e); }
                try { await Task.Delay(PollEvery, cancellation); } catch (OperationCanceledException) { return; }
            }
        }

        await Task.WhenAll(Stream(), Poll());
    }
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
        loop = Task.Run(() => PairWatch.Listen(relay, server, topic, async ev =>
        {
            Message m;
            try { m = Protocol.Decode(ev.Message, key, Protocol.PairAad); } catch { return; }
            if (m.Type != "join" || m.Nonce == null || m.Pub == null || m.From == null || !handled.Add(m.Nonce)) return;
            using var mine = Crypto.NewKey();
            byte[] shared = Crypto.Agree(mine, m.Pub);
            try
            {
                await relay.Publish(server, topic, Protocol.Encode(new Message { Type = "offer", Nonce = m.Nonce, Pub = Crypto.Public(mine) }, key, Protocol.PairAad), null, stop.Token);
                Requested?.Invoke(new JoinRequest(m.Nonce, m.From, Crypto.CleanName(m.Name, "새 기기"), m.Platform ?? "", PairCode.Sas(shared), Crypto.Hkdf(shared, "ClipBridge/v1/wrap")));
            }
            catch
            {
                // The answer did not go out: forget this request, so it is read and answered again on the next read.
                handled.Remove(m.Nonce);
                throw;
            }
            finally { CryptographicOperations.ZeroMemory(shared); }
        }, e => Failed?.Invoke(e.Message), stop.Token));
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

        var listening = Task.Run(() => PairWatch.Listen(relay, server, topic, ev =>
        {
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
        }, null, timeout.Token));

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
