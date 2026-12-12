using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ClipBridge;

public enum SyncState { Connecting, Online, Offline }

/// <summary>Keeps this device subscribed to its group, sends clips and applies group changes.</summary>
public sealed class Sync : IAsyncDisposable
{
    readonly IRelay relay;
    readonly CancellationTokenSource lifetime = new();
    readonly HashSet<string> seen = new();
    readonly Queue<string> seenOrder = new();
    readonly long startedAt = Crypto.Now;
    readonly string platform;
    CancellationTokenSource? round;
    /// <summary>Set while waiting to retry after a failed connection; cancelling it retries at once.</summary>
    CancellationTokenSource? retryWait;
    Task? loop;
    volatile bool needHello = true;
    long lastAnswer, lastAsk;
    readonly Dictionary<string, long> sentKeys = new(), receivedKeys = new();
    /// <summary>How long a sent or received clip is remembered to catch it coming back from another device.</summary>
    const long EchoWindow = 10 * 60_000;
    /// <summary>A device counts as online when heard from within this time (devices say hello every 4 minutes).</summary>
    public static readonly TimeSpan FreshWindow = TimeSpan.FromMinutes(10);
    static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMinutes(4);
    /// <summary>A device that does not answer within this time is shown as offline.</summary>
    public static TimeSpan AnswerTimeout { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>Allowed clock difference between devices when matching answers to a question.</summary>
    const long ClockSlack = 120_000;

    public DeviceState State { get; }
    public SyncState Status { get; private set; } = SyncState.Connecting;
    public string StatusText { get; private set; } = "연결 중";
    public event Action? StatusChanged;
    /// <summary>A clip from another device. The flag is true when it is recent enough to put on the clipboard.</summary>
    public event Func<Clip, bool, Task>? Received;

    public Sync(IRelay relay, DeviceState state, string platform = "windows")
    {
        this.relay = relay;
        State = state;
        this.platform = platform;
    }

    void Set(SyncState status, string text)
    {
        if (Status == status && StatusText == text) return;
        Status = status;
        StatusText = text;
        AppPaths.WriteLog(text);
        StatusChanged?.Invoke();
    }

    public void Start() => loop ??= Task.Run(Run);

    async Task Run()
    {
        int failures = 0;
        while (!lifetime.IsCancellationRequested)
        {
            var group = State.Group;
            var current = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            round = current;
            try
            {
                Set(SyncState.Connecting, failures == 0 ? "연결 중" : "다시 연결 중");
                if (needHello)
                {
                    needHello = false;
                    try { await SendHello(current.Token, ask: true); } catch { needHello = true; throw; }
                    ExpectAnswers();
                }
                _ = Heartbeat(current.Token);
                string since = State.Cursor ?? "12h";
                var subscription = relay.Subscribe(group.Server, group.Topic, since, async ev =>
                {
                    if (failures > 0 || Status != SyncState.Online) { failures = 0; Set(SyncState.Online, "연결됨"); }
                    await Handle(group, ev, current.Token);
                }, current.Token);
                // The stream only reports itself once data arrives; treat an open stream as online after a moment.
                var opened = await Task.WhenAny(subscription, Task.Delay(1500, current.Token));
                if (opened != subscription) { failures = 0; Set(SyncState.Online, "연결됨"); }
                await subscription;
                if (current.IsCancellationRequested && !lifetime.IsCancellationRequested) continue; // Group changed.
                throw new IOException("연결이 끊겼습니다.");
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
            catch (OperationCanceledException) when (current.IsCancellationRequested) { continue; }
            catch (Exception e)
            {
                failures++;
                int wait = new[] { 2, 5, 15, 30, 60 }[Math.Min(failures - 1, 4)];
                Set(SyncState.Offline, $"오프라인 · {wait}초 후 다시 연결 ({Short(e)})");
                using var waiting = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                retryWait = waiting;
                try { await Task.Delay(TimeSpan.FromSeconds(wait), waiting.Token); }
                catch { if (lifetime.IsCancellationRequested) return; }
                finally { retryWait = null; }
            }
            finally { round = null; try { current.Cancel(); } catch { } current.Dispose(); }
        }
    }

    /// <summary>Says hello every few minutes so the other devices can show this one as online.</summary>
    async Task Heartbeat(CancellationToken cancellation)
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                await Task.Delay(HeartbeatInterval, cancellation);
                try { await SendHello(cancellation); } catch (Exception e) when (e is not OperationCanceledException) { }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Gives the other devices a moment to answer, then shows the silent ones as offline.</summary>
    void ExpectAnswers()
    {
        long since = Crypto.Now - ClockSlack;
        Interlocked.Exchange(ref lastAsk, Crypto.Now);
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(AnswerTimeout, lifetime.Token); } catch { return; }
            if (Status == SyncState.Online) State.MarkSilentAway(since);
        });
    }

    /// <summary>True when a device should be asked to answer: it was not heard from lately or looked offline.</summary>
    bool NeedsCheck() => Crypto.Now - Interlocked.Read(ref lastAsk) > (long)AnswerTimeout.TotalMilliseconds
        && State.Members.Any(m => m.Value.Away || Crypto.Now - m.Value.LastSeen > (long)FreshWindow.TotalMilliseconds);

    /// <summary>True when the device was heard from recently and did not close or miss a check, and this device is connected.</summary>
    public bool IsOnline(Member member) => Status == SyncState.Online && !member.Away && Crypto.Now - member.LastSeen < (long)FreshWindow.TotalMilliseconds;

    static string Short(Exception e) => e is HttpRequestException ? "인터넷 연결 확인" : e.Message;

    /// <summary>Connects again now: skips the wait after a failure, or reopens the connection and asks the other devices to answer.</summary>
    public void Reconnect()
    {
        var waiting = retryWait;
        if (waiting != null) { try { waiting.Cancel(); } catch (ObjectDisposedException) { } return; }
        Resubscribe();
    }

    /// <summary>Restarts the subscription, for example after the group changed.</summary>
    void Resubscribe() { needHello = true; try { round?.Cancel(); } catch (ObjectDisposedException) { } }

    bool FirstSeen(string id)
    {
        lock (seen)
        {
            if (!seen.Add(id)) return false;
            seenOrder.Enqueue(id);
            while (seenOrder.Count > 512) seen.Remove(seenOrder.Dequeue());
            return true;
        }
    }

    async Task Handle(Group group, RelayEvent ev, CancellationToken cancellation)
    {
        try
        {
            Message m;
            try { m = Protocol.Decode(ev.Message, group.EncKey, Protocol.MsgAad); }
            catch { return; } // Not ours or tampered.
            if (m.From == null || m.From == State.DeviceId || !FirstSeen(ev.Id)) return;
            switch (m.Type)
            {
                case "hello":
                    bool known = State.Members.Any(x => x.Key == m.From);
                    State.SeeMember(m.From, m.Name ?? "", m.Platform, m.Pub, m.Time);
                    bool fresh = m.Time > Crypto.Now - 600_000;
                    // Introduce ourselves to a new member, and answer a device that just came online.
                    if ((!known && m.Time > startedAt - 600_000) || (m.Ask == true && fresh && Crypto.Now - Interlocked.Read(ref lastAnswer) > 20_000))
                    {
                        Interlocked.Exchange(ref lastAnswer, Crypto.Now);
                        await SendHello(cancellation);
                    }
                    break;
                case "bye":
                    State.MarkAway(m.From, m.Time);
                    break;
                case "leave":
                    State.RemoveMember(m.From);
                    break;
                case "clip":
                    State.SeeMember(m.From, m.Name ?? "", null, null, m.Time);
                    // The sender asks when it has not heard from some devices lately: answer so it shows this one as online.
                    if (m.Ask == true && m.Time > Crypto.Now - 600_000) await SendHello(cancellation);
                    var clip = await ReadClip(group, m, ev, cancellation);
                    if (clip == null) break;
                    string key = Protocol.EchoKey(clip.Mime, clip.Data, clip.FileName);
                    if (Remembered(sentKeys, key))
                    {
                        // Another device copied what this one sent and sent it back: nothing new here.
                        AppPaths.WriteLog($"되돌아온 항목은 무시했습니다 ({clip.FromName}).");
                        break;
                    }
                    Remember(receivedKeys, key);
                    if (Received != null) await Received(clip, m.Time > startedAt - 120_000 && m.Time > Crypto.Now - 600_000);
                    break;
                case "rotate":
                    ApplyRotation(group, m);
                    break;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException) { AppPaths.WriteLog("수신 처리 실패: " + e.Message); }
        finally { State.SetCursor(ev.Id); }
    }

    async Task<Clip?> ReadClip(Group group, Message m, RelayEvent ev, CancellationToken cancellation)
    {
        if (m.Id == null || !Guid.TryParse(m.Id, out _) || m.Mime == null || m.Sha == null || m.Size <= 0 || m.Size > Protocol.MaxData) return null;
        byte[] data;
        if (m.Blob == true)
        {
            if (ev.AttachmentUrl == null) return null;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            byte[] packet = await relay.Download(group.Server, ev.AttachmentUrl, Protocol.MaxData + 64, cancellation);
            data = Crypto.Open(group.EncKey, packet, Protocol.BlobAad(m.Id));
            AppPaths.WriteLog($"받음: {m.Mime} {packet.Length / 1024} KB, 내려받기 {watch.ElapsedMilliseconds} ms, 보낸 뒤 {Math.Max(0, Crypto.Now - m.Time) / 1000.0:0.0}초");
        }
        else data = Encoding.UTF8.GetBytes(m.Text ?? "");
        if (data.Length != m.Size || Crypto.Sha(data) != m.Sha) throw new CryptographicException("수신한 내용의 무결성 검사에 실패했습니다.");
        Protocol.ValidateContent(m.Mime, data, m.File);
        return new Clip(m.Id, m.From!, Crypto.CleanName(m.Name, "기기"), m.Time, m.Mime, data, m.File);
    }

    static void Remember(Dictionary<string, long> keys, string key)
    {
        lock (keys)
        {
            keys[key] = Crypto.Now;
            if (keys.Count > 64) foreach (var old in keys.Where(k => Crypto.Now - k.Value > EchoWindow).Select(k => k.Key).ToList()) keys.Remove(old);
        }
    }

    static bool Remembered(Dictionary<string, long> keys, string key)
    {
        lock (keys) return keys.TryGetValue(key, out long at) && Crypto.Now - at < EchoWindow;
    }

    /// <summary>True when this content just arrived from another device, so copying it again should not send it back.</summary>
    public bool JustReceived(string mime, byte[] data) => Remembered(receivedKeys, Protocol.EchoKey(mime, data));

    void ApplyRotation(Group group, Message m)
    {
        if (m.Keys == null || m.Eph == null || !m.Keys.TryGetValue(State.DeviceId, out var wrapped)) return;
        byte[] shared = Crypto.Agree(State.Key, m.Eph);
        try
        {
            byte[] root = Crypto.Open(Crypto.Hkdf(shared, "ClipBridge/v1/rotate"), Crypto.FromB64(wrapped), "ClipBridge/v1/rotate:" + State.DeviceId);
            if (root.Length != 32) return;
            State.SetGroup(group with { Root = Crypto.B64(root) }, keepMembers: true);
            foreach (string id in m.Removed ?? new()) State.RemoveMember(id);
            AppPaths.WriteLog("그룹 키가 교체되었습니다.");
            Resubscribe();
        }
        finally { CryptographicOperations.ZeroMemory(shared); }
    }

    Task SendHello(CancellationToken cancellation, bool ask = false)
    {
        var g = State.Group;
        var m = new Message { Type = "hello", From = State.DeviceId, Name = State.Name, Platform = platform, Pub = State.Public, Time = Crypto.Now, Ask = ask ? true : null };
        return relay.Publish(g.Server, g.Topic, Protocol.Encode(m, g.EncKey, Protocol.MsgAad), null, cancellation);
    }

    /// <summary>Encrypts and sends a clip to every device in the group.</summary>
    public async Task<Clip> Send(string mime, byte[] data, CancellationToken cancellation = default, string? id = null, string? fileName = null)
    {
        Protocol.ValidateContent(mime, data, fileName);
        var g = State.Group;
        id ??= Guid.NewGuid().ToString();
        bool ask = NeedsCheck();
        bool inline = fileName == null && mime == "text/plain" && data.Length <= Protocol.MaxInlineText;
        var m = new Message
        {
            Type = "clip", Id = id, From = State.DeviceId, Name = State.Name, Time = Crypto.Now, Mime = mime, Size = data.Length, Sha = Crypto.Sha(data),
            Text = inline ? Encoding.UTF8.GetString(data) : null, Blob = inline ? null : true, Ask = ask ? true : null, File = fileName,
        };
        byte[]? blob = inline ? null : Crypto.Seal(g.EncKey, data, Protocol.BlobAad(id));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await relay.Publish(g.Server, g.Topic, Protocol.Encode(m, g.EncKey, Protocol.MsgAad), blob, linked.Token);
        AppPaths.WriteLog($"보냄: {(fileName != null ? "파일 " : "")}{mime} {(blob?.Length ?? data.Length) / 1024} KB, 올리기 {watch.ElapsedMilliseconds} ms");
        Remember(sentKeys, Protocol.EchoKey(mime, data, fileName));
        if (ask) ExpectAnswers();
        return new Clip(id, State.DeviceId, State.Name, m.Time, mime, data, fileName);
    }

    public PairInvite Invite() => new(relay, State);

    /// <summary>Joins another device's group using its code.</summary>
    public async Task Join(string server, string code, Action<string> showSas, CancellationToken cancellation)
    {
        var group = await PairJoin.Join(relay, server, code, State, showSas, cancellation);
        await LeaveCurrent(cancellation);
        State.SetGroup(group, keepMembers: false);
        Resubscribe();
    }

    async Task LeaveCurrent(CancellationToken cancellation)
    {
        var old = State.Group;
        if (!State.Members.Any()) return;
        var m = new Message { Type = "leave", From = State.DeviceId, Name = State.Name, Time = Crypto.Now };
        try { await relay.Publish(old.Server, old.Topic, Protocol.Encode(m, old.EncKey, Protocol.MsgAad), null, cancellation); }
        catch (Exception e) { AppPaths.WriteLog("그룹 나가기 알림 실패: " + e.Message); }
    }

    /// <summary>Leaves the group: this device starts a new group of its own.</summary>
    public async Task Leave(CancellationToken cancellation)
    {
        await LeaveCurrent(cancellation);
        State.SetGroup(Group.Create(State.Group.Server), keepMembers: false);
        Resubscribe();
    }

    /// <summary>Removes a device by moving everyone else to a new group key that the removed device never receives.</summary>
    public async Task Remove(string deviceId, CancellationToken cancellation)
    {
        var old = State.Group;
        byte[] root = Crypto.Random(32);
        using var eph = Crypto.NewKey();
        var keys = new Dictionary<string, string>();
        foreach (var (id, member) in State.Members)
        {
            if (id == deviceId || member.Pub == null) continue;
            byte[] shared = Crypto.Agree(eph, member.Pub);
            try { keys[id] = Crypto.B64(Crypto.Seal(Crypto.Hkdf(shared, "ClipBridge/v1/rotate"), root, "ClipBridge/v1/rotate:" + id)); }
            finally { CryptographicOperations.ZeroMemory(shared); }
        }
        var m = new Message { Type = "rotate", From = State.DeviceId, Time = Crypto.Now, Eph = Crypto.Public(eph), Keys = keys, Removed = new() { deviceId } };
        await relay.Publish(old.Server, old.Topic, Protocol.Encode(m, old.EncKey, Protocol.MsgAad), null, cancellation);
        State.SetGroup(old with { Root = Crypto.B64(root) }, keepMembers: true);
        State.RemoveMember(deviceId);
        Resubscribe();
    }

    /// <summary>Moves this device (alone) to another relay server.</summary>
    public async Task ChangeServer(string server, CancellationToken cancellation)
    {
        server = Group.CheckServer(server);
        await LeaveCurrent(cancellation);
        State.SetGroup(Group.Create(server), keepMembers: false);
        Resubscribe();
    }

    public async Task Rename(string name, CancellationToken cancellation)
    {
        State.SetName(name);
        await SendHello(cancellation);
    }

    /// <summary>Tells the other devices that this one is closing, so they show it as offline at once.</summary>
    public async Task SayBye(TimeSpan timeout)
    {
        if (Status != SyncState.Online || !State.Members.Any()) return;
        var g = State.Group;
        var m = new Message { Type = "bye", From = State.DeviceId, Name = State.Name, Time = Crypto.Now };
        using var cts = new CancellationTokenSource(timeout);
        try { await relay.Publish(g.Server, g.Topic, Protocol.Encode(m, g.EncKey, Protocol.MsgAad), null, cts.Token); }
        catch (Exception e) { AppPaths.WriteLog("종료 알림 실패: " + e.Message); }
    }

    public async ValueTask DisposeAsync()
    {
        await SayBye(TimeSpan.FromSeconds(2));
        lifetime.Cancel();
        if (loop != null) try { await loop.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
        lifetime.Dispose();
    }
}
