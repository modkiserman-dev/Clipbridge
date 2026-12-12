using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ClipBridge;

public sealed record RelayEvent(string Id, string Message, string? AttachmentUrl, long AttachmentSize);

/// <summary>Transport for encrypted messages. <see cref="NtfyRelay"/> in the app, an in-memory relay in the self-test.</summary>
public interface IRelay
{
    Task Publish(string server, string topic, string message, byte[]? attachment, CancellationToken cancellation);
    /// <summary>Streams messages until the connection ends or is cancelled.</summary>
    Task Subscribe(string server, string topic, string since, Func<RelayEvent, Task> onEvent, CancellationToken cancellation);
    Task<IReadOnlyList<RelayEvent>> Poll(string server, string topic, string since, CancellationToken cancellation);
    Task<byte[]> Download(string server, string url, long max, CancellationToken cancellation);
}

public sealed class NtfyRelay : IRelay
{
    static readonly HttpClient Http = CreateClient();

    /// <summary>The access token for servers that require one; read before every request, so a changed token applies at once.</summary>
    readonly Func<string?> token;

    public NtfyRelay(Func<string?>? token = null) => this.token = token ?? (() => null);

    /// <summary>Checks a token typed in the settings: printable ASCII without spaces, so it is safe in an HTTP header.</summary>
    public static string? CheckToken(string? value)
    {
        string t = (value ?? "").Trim();
        if (t.Length == 0) return null;
        if (t.Length > 200 || t.Any(c => c <= ' ' || c > '~')) throw new ArgumentException("접근 토큰에는 영문, 숫자와 기호만 쓸 수 있습니다(공백 없이).");
        return t;
    }

    HttpRequestMessage Request(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);
        string? t = token();
        if (!string.IsNullOrEmpty(t)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", t);
        return request;
    }

    /// <summary>Turns the server's refusals into messages that say what to do.</summary>
    static void Check(HttpResponseMessage response)
    {
        int code = (int)response.StatusCode;
        if (code is 401 or 403) throw new UnauthorizedAccessException("중계 서버가 접근을 거부했습니다. 설정 → 고급의 접근 토큰을 확인해 주세요.");
        if (code == 413) throw new IOException("서버가 허용하는 크기를 넘었습니다.");
        if (code == 429) throw new IOException("중계 서버의 사용 한도에 걸렸습니다. 잠시 후 다시 시도해 주세요.");
        response.EnsureSuccessStatusCode();
    }

    static HttpClient CreateClient()
    {
        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ClipBridge/" + Updater.Current);
        return http;
    }

    static string TopicUrl(string server, string topic) => server.TrimEnd('/') + "/" + topic;

    public async Task Publish(string server, string topic, string message, byte[]? attachment, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(attachment == null ? TimeSpan.FromSeconds(20) : TimeSpan.FromMinutes(5));
        using var request = Request(attachment == null ? HttpMethod.Post : HttpMethod.Put, TopicUrl(server, topic));
        request.Headers.Add("Firebase", "no");
        if (attachment == null) request.Content = new StringContent(message, Encoding.ASCII, "text/plain");
        else
        {
            request.Content = new ByteArrayContent(attachment);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            request.Headers.Add("Filename", "clip.bin");
            request.Headers.Add("Message", message);
        }
        using var response = await Http.SendAsync(request, timeout.Token);
        Check(response);
    }

    static RelayEvent? Parse(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var e = doc.RootElement;
        if (!e.TryGetProperty("event", out var type) || type.GetString() != "message") return null;
        string id = e.GetProperty("id").GetString() ?? "";
        string message = e.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
        string? url = null;
        long size = 0;
        if (e.TryGetProperty("attachment", out var a) && a.ValueKind == JsonValueKind.Object)
        {
            url = a.TryGetProperty("url", out var u) ? u.GetString() : null;
            size = a.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
        }
        return new RelayEvent(id, message, url, size);
    }

    public async Task Subscribe(string server, string topic, string since, Func<RelayEvent, Task> onEvent, CancellationToken cancellation)
    {
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        watchdog.CancelAfter(TimeSpan.FromSeconds(120));
        using var request = Request(HttpMethod.Get, TopicUrl(server, topic) + "/json?since=" + Uri.EscapeDataString(since));
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, watchdog.Token);
        Check(response);
        await using var stream = await response.Content.ReadAsStreamAsync(watchdog.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (true)
        {
            // ntfy sends a keepalive every 45 seconds; a silent connection is treated as dead.
            watchdog.CancelAfter(TimeSpan.FromSeconds(120));
            string? line = await reader.ReadLineAsync(watchdog.Token);
            if (line == null) return;
            if (line.Length == 0 || line.Length > 64 * 1024) continue;
            RelayEvent? ev;
            try { ev = Parse(line); } catch (JsonException) { continue; }
            if (ev != null) await onEvent(ev);
        }
    }

    public async Task<IReadOnlyList<RelayEvent>> Poll(string server, string topic, string since, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = Request(HttpMethod.Get, TopicUrl(server, topic) + "/json?poll=1&since=" + Uri.EscapeDataString(since));
        using var response = await Http.SendAsync(request, timeout.Token);
        Check(response);
        string text = await response.Content.ReadAsStringAsync(timeout.Token);
        var list = new List<RelayEvent>();
        foreach (string line in text.Split('\n'))
        {
            if (line.Length == 0 || line.Length > 64 * 1024) continue;
            try { if (Parse(line) is { } ev) list.Add(ev); } catch (JsonException) { }
        }
        return list;
    }

    public async Task<byte[]> Download(string server, string url, long max, CancellationToken cancellation)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" || !string.Equals(u.Host, new Uri(server).Host, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("첨부 파일 주소가 올바르지 않습니다.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var request = Request(HttpMethod.Get, u.ToString());
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if ((int)response.StatusCode == 404) throw new FileNotFoundException("첨부 파일이 만료되었습니다. 보낸 지 오래되어 서버에서 지워졌습니다.");
        Check(response);
        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var output = new MemoryStream();
        byte[] buffer = new byte[81920];
        int n;
        while ((n = await input.ReadAsync(buffer, timeout.Token)) > 0)
        {
            if (output.Length + n > max) throw new InvalidDataException("첨부 파일이 너무 큽니다.");
            output.Write(buffer, 0, n);
        }
        return output.ToArray();
    }
}

/// <summary>In-process relay used by the self-test.</summary>
public sealed class MemoryRelay : IRelay
{
    readonly object sync = new();
    readonly Dictionary<string, List<RelayEvent>> topics = new();
    readonly Dictionary<string, byte[]> files = new();
    int counter;

    public Task Publish(string server, string topic, string message, byte[]? attachment, CancellationToken cancellation)
    {
        lock (sync)
        {
            string id = "m" + (++counter).ToString("D6");
            string? url = null;
            if (attachment != null) { url = server.TrimEnd('/') + "/file/" + id + ".bin"; files[url] = attachment; }
            if (!topics.TryGetValue(topic, out var list)) topics[topic] = list = new();
            list.Add(new RelayEvent(id, message, url, attachment?.Length ?? 0));
        }
        return Task.CompletedTask;
    }

    List<RelayEvent> After(string topic, string since)
    {
        lock (sync)
        {
            if (!topics.TryGetValue(topic, out var list)) return new();
            int at = list.FindIndex(e => e.Id == since);
            return (at >= 0 ? list.Skip(at + 1) : list).ToList();
        }
    }

    public async Task Subscribe(string server, string topic, string since, Func<RelayEvent, Task> onEvent, CancellationToken cancellation)
    {
        string cursor = since;
        while (!cancellation.IsCancellationRequested)
        {
            foreach (var e in After(topic, cursor)) { await onEvent(e); cursor = e.Id; }
            await Task.Delay(20, cancellation);
        }
    }

    public Task<IReadOnlyList<RelayEvent>> Poll(string server, string topic, string since, CancellationToken cancellation) => Task.FromResult<IReadOnlyList<RelayEvent>>(After(topic, since));

    public Task<byte[]> Download(string server, string url, long max, CancellationToken cancellation)
    {
        lock (sync) return files.TryGetValue(url, out var b) && b.Length <= max ? Task.FromResult(b) : throw new FileNotFoundException();
    }
}
