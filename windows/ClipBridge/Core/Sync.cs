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
    /// <summary>Progress of a large file being received, for the status line.</summary>
    public event Action<string>? Receiving;
    /// <summary>A large file started or stopped arriving.</summary>
    public event Action? TransferChanged;
    volatile CancellationTokenSource? receiveCancel;
    public bool ReceivingLarge => receiveCancel != null;

    /// <summary>Stops the large file that is arriving now; the partial file is deleted.</summary>
    public void CancelReceive() { try { receiveCancel?.Cancel(); } catch (ObjectDisposedException) { } }
    /// <summary>Files secret mode: progress messages say "파일" instead of the file's name.</summary>
    public Func<bool> HideNames { get; set; } = () => false;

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

    public void Start()
    {
        if (loop != null) return;
        // Leftovers of large files whose download was cut off when the app last closed.
        try { if (Directory.Exists(IncomingFolder)) foreach (string f in Directory.EnumerateFiles(IncomingFolder, "*.part")) TryDelete(f); } catch { }
        loop = Task.Run(Run);
    }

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
                    // A file sent only to some devices: the others skip it without downloading anything.
                    if (m.To != null && !m.To.Contains(State.DeviceId)) break;
                    var clip = await ReadClip(group, m, ev, cancellation);
                    if (clip == null) break;
                    string key = clip.DataPath != null ? "f:" + m.Sha : Protocol.EchoKey(clip.Mime, clip.Data, clip.FileName);
                    if (Remembered(sentKeys, key))
                    {
                        // Another device copied what this one sent and sent it back: nothing new here.
                        AppPaths.WriteLog($"되돌아온 항목은 무시했습니다 ({clip.FromName}).");
                        if (clip.DataPath != null) TryDelete(clip.DataPath);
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
        if (m.Parts != null) return await ReadParts(group, m, cancellation);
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

    /// <summary>Where large files are put together while they arrive, before they are moved to Downloads.</summary>
    public static string IncomingFolder => Path.Combine(AppPaths.Root, "incoming");

    /// <summary>
    /// A large file: its parts were published as "part" messages just before this clip. They are found by reading the
    /// topic's recent messages, downloaded one at a time, decrypted and written to a temporary file, never held whole in memory.
    /// </summary>
    async Task<Clip?> ReadParts(Group group, Message m, CancellationToken cancellation)
    {
        if (m.Id == null || !Guid.TryParse(m.Id, out _) || m.Mime == null || m.Sha == null || m.File == null || m.Parts is not int count) return null;
        if (m.Size <= Protocol.MaxData || m.Size > Protocol.MaxFileFor(group.Server) || count != Protocol.PartCount(m.Size)) return null;
        if (Protocol.CleanFileName(m.File) != m.File || Protocol.CleanMime(m.Mime) != m.Mime) return null;

        var urls = new string?[count];
        foreach (var e in await relay.Poll(group.Server, group.Topic, "12h", cancellation))
        {
            if (e.AttachmentUrl == null) continue;
            Message p;
            try { p = Protocol.Decode(e.Message, group.EncKey, Protocol.MsgAad); } catch { continue; }
            if (p.Type == "part" && p.Id == m.Id && p.From == m.From && p.Parts == count && p.Part is int i && i >= 0 && i < count) urls[i] ??= e.AttachmentUrl;
        }
        int missing = urls.Count(u => u == null);
        if (missing > 0) throw new IOException($"파일 조각 {missing}개를 찾지 못했습니다({m.File}). 보낸 지 12시간이 지났을 수 있습니다.");

        Directory.CreateDirectory(IncomingFolder);
        string temp = Path.Combine(IncomingFolder, m.Id + ".part");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var outer = cancellation;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(outer);
        receiveCancel = stop;
        TransferChanged?.Invoke();
        cancellation = stop.Token;
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                for (int i = 0; i < count; i++)
                {
                    Receiving?.Invoke($"파일 받는 중… {(HideNames() ? "" : m.File + " ")}({i + 1}/{count})");
                    byte[] packet = await relay.Download(group.Server, urls[i]!, Protocol.PartSize + 64, cancellation);
                    byte[] data = Crypto.Open(group.EncKey, packet, Protocol.PartAad(m.Id, i));
                    long expected = i < count - 1 ? Protocol.PartSize : m.Size - (long)Protocol.PartSize * (count - 1);
                    if (data.Length != expected) throw new CryptographicException("파일 조각의 크기가 올바르지 않습니다.");
                    sha.AppendData(data);
                    await output.WriteAsync(data, cancellation);
                    total += data.Length;
                }
            }
            if (total != m.Size || Crypto.B64(sha.GetHashAndReset()) != m.Sha) throw new CryptographicException("수신한 파일의 무결성 검사에 실패했습니다.");
            AppPaths.WriteLog($"받음: 큰 파일 {m.Mime} {m.Size / 1048576.0:0.0} MB ({count}조각), 내려받기 {watch.ElapsedMilliseconds / 1000.0:0.0}초");
            return new Clip(m.Id, m.From!, Crypto.CleanName(m.Name, "기기"), m.Time, m.Mime, Array.Empty<byte>(), m.File, temp);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !outer.IsCancellationRequested)
        {
            // Cancelled with the button: this file is skipped, and the next messages are read as usual.
            TryDelete(temp);
            AppPaths.WriteLog($"큰 파일 받기를 취소했습니다 ({m.Size / 1048576.0:0.0} MB).");
            Receiving?.Invoke("파일 받기를 취소했습니다" + (HideNames() ? "." : $": {m.File}"));
            return null;
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
        finally
        {
            receiveCancel = null;
            TransferChanged?.Invoke();
        }
    }

    static void TryDelete(string path) { try { File.Delete(path); } catch { } }

    /// <summary>
    /// Sends a file larger than <see cref="Protocol.MaxData"/> straight from disk: each part is read, encrypted and
    /// uploaded on its own, then a clip message names the parts. Older versions ignore both.
    /// </summary>
    public async Task SendFile(string path, string mime, string fileName, string id, IProgress<string>? progress = null, CancellationToken cancellation = default, IReadOnlyList<string>? to = null)
    {
        var g = State.Group;
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException($"{fileName}: 파일을 찾지 못했습니다.");
        if (info.Length <= Protocol.MaxData || info.Length > Protocol.MaxFileFor(g.Server)) throw new InvalidDataException($"{fileName}: 크기가 올바르지 않습니다.");
        if (Protocol.CleanFileName(fileName) != fileName || Protocol.CleanMime(mime) != mime) throw new InvalidDataException("파일 이름이나 형식이 올바르지 않습니다.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
        int count = Protocol.PartCount(info.Length);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        long total = 0;
        await using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var buffer = new byte[Protocol.PartSize];
            for (int i = 0; i < count; i++)
            {
                progress?.Report($"{i + 1}/{count}");
                int n = await input.ReadAtLeastAsync(buffer, Math.Min(Protocol.PartSize, (int)Math.Min(int.MaxValue, info.Length - total)), throwOnEndOfStream: true, linked.Token);
                byte[] chunk = n == buffer.Length ? buffer : buffer[..n];
                sha.AppendData(chunk);
                total += n;
                var part = new Message { Type = "part", Id = id, From = State.DeviceId, Time = Crypto.Now, Part = i, Parts = count };
                await relay.Publish(g.Server, g.Topic, Protocol.Encode(part, g.EncKey, Protocol.MsgAad), Crypto.Seal(g.EncKey, chunk, Protocol.PartAad(id, i)), linked.Token);
            }
        }
        if (total != info.Length) throw new IOException($"{fileName}: 보내는 동안 파일이 바뀌었습니다.");
        string hash = Crypto.B64(sha.GetHashAndReset());
        bool ask = NeedsCheck();
        var m = new Message
        {
            Type = "clip", Id = id, From = State.DeviceId, Name = State.Name, Time = Crypto.Now, Mime = mime, Size = info.Length, Sha = hash,
            File = fileName, Parts = count, Ask = ask ? true : null, To = to?.ToList(),
        };
        await relay.Publish(g.Server, g.Topic, Protocol.Encode(m, g.EncKey, Protocol.MsgAad), null, linked.Token);
        AppPaths.WriteLog($"보냄: 큰 파일 {mime} {info.Length / 1048576.0:0.0} MB ({count}조각), 올리기 {watch.ElapsedMilliseconds / 1000.0:0.0}초");
        Remember(sentKeys, "f:" + hash);
        if (ask) ExpectAnswers();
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

    /// <summary>Encrypts and sends a clip to every device in the group, or only to the devices in <paramref name="to"/>.</summary>
    public async Task<Clip> Send(string mime, byte[] data, CancellationToken cancellation = default, string? id = null, string? fileName = null, IReadOnlyList<string>? to = null)
    {
        Protocol.ValidateContent(mime, data, fileName);
        var g = State.Group;
        id ??= Guid.NewGuid().ToString();
        bool ask = NeedsCheck();
        bool inline = fileName == null && mime == "text/plain" && data.Length <= Protocol.MaxInlineText;
        var m = new Message
        {
            Type = "clip", Id = id, From = State.DeviceId, Name = State.Name, Time = Crypto.Now, Mime = mime, Size = data.Length, Sha = Crypto.Sha(data),
            Text = inline ? Encoding.UTF8.GetString(data) : null, Blob = inline ? null : true, Ask = ask ? true : null, File = fileName, To = to?.ToList(),
        };
        byte[]? blob = inline ? null : Crypto.Seal(g.EncKey, data, Protocol.BlobAad(id));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await relay.Publish(g.Server, g.Topic, Protocol.Encode(m, g.EncKey, Protocol.MsgAad), blob, linked.Token);
        AppPaths.WriteLog($"보냄: {(fileName != null ? "파일 " : "")}{mime} {(blob?.Length ?? data.Length) / 1024} KB, 올리기 {watch.ElapsedMilliseconds} ms");
        Remember(sentKeys, Protocol.EchoKey(mime, data, fileName));
        if (ask) ExpectAnswers();
        return new Clip(id, State.DeviceId, State.Name, m.Time, mime, data, fileName, To: to);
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
    /// <param name="token">The access token for the new server; it replaces the old one after the old server is told this device left.</param>
    public async Task ChangeServer(string server, CancellationToken cancellation, string? token = null)
    {
        server = Group.CheckServer(server);
        await LeaveCurrent(cancellation);
        State.SetToken(token);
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
