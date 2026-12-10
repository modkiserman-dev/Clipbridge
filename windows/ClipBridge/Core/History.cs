using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ClipBridge;

public enum HistoryKind { Text, Image }

public sealed record HistoryItem(string Id, HistoryKind Kind, long Time, string Origin, string? Text, string? File, bool Pinned = false);

/// <summary>Keeps the latest texts and images (up to 50 each, pinned items in addition) under %LOCALAPPDATA%\ClipBridge\history.</summary>
public sealed class History
{
    public const int MaxPerKind = 50;
    public const int MaxTextLength = 1_000_000;
    readonly object sync = new();
    readonly string dir;
    readonly string index;
    List<HistoryItem> items = new();
    public event Action? Changed;
    /// <summary>How many unpinned items of each kind to keep (0 to 50).</summary>
    public Func<HistoryKind, int> Limit { get; set; } = _ => MaxPerKind;

    public History(string dir)
    {
        this.dir = dir;
        index = Path.Combine(dir, "index.json");
        Directory.CreateDirectory(dir);
        try { if (File.Exists(index)) items = JsonSerializer.Deserialize<List<HistoryItem>>(File.ReadAllText(index), Protocol.Json) ?? new(); }
        catch (Exception e) { AppPaths.WriteLog("기록 목록을 읽지 못했습니다: " + e.Message); items = new(); }
        items.RemoveAll(i => i.Kind == HistoryKind.Image && (i.File == null || !System.IO.File.Exists(Path.Combine(dir, i.File))));
    }

    public IReadOnlyList<HistoryItem> Items(HistoryKind kind)
    {
        lock (sync) return items.Where(i => i.Kind == kind).OrderByDescending(i => i.Pinned).ThenByDescending(i => i.Time).ToList();
    }

    public string ImagePath(HistoryItem item) => Path.Combine(dir, item.File!);

    public static string ImageMime(HistoryItem item) => item.File != null && item.File.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? "image/jpeg" : "image/png";

    public HistoryItem? Add(Clip clip, string? origin = null)
    {
        origin ??= clip.FromName;
        byte[] raw = clip.Data;
        HistoryItem item;
        lock (sync)
        {
            // Strictly increasing times keep the order stable even for items added in the same millisecond.
            long time = Math.Max(Crypto.Now, items.Count == 0 ? 0 : items.Max(i => i.Time) + 1);
            if (clip.Mime == "text/plain")
            {
                string text = Encoding.UTF8.GetString(raw);
                if (Limit(HistoryKind.Text) <= 0) return null;
                if (string.IsNullOrWhiteSpace(text) || text.Length > MaxTextLength) return null;
                var same = items.FirstOrDefault(i => i.Kind == HistoryKind.Text && i.Text == text);
                if (same != null) items.Remove(same);
                item = new HistoryItem(clip.Id, HistoryKind.Text, time, origin, text, null, same?.Pinned ?? false);
            }
            else
            {
                if (Limit(HistoryKind.Image) <= 0) return null;
                string name = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant()[..32] + (clip.Mime == "image/jpeg" ? ".jpg" : ".png");
                var same = items.FirstOrDefault(i => i.Kind == HistoryKind.Image && i.File == name);
                if (same != null) items.Remove(same);
                else System.IO.File.WriteAllBytes(Path.Combine(dir, name), raw);
                item = new HistoryItem(clip.Id, HistoryKind.Image, time, origin, null, name, same?.Pinned ?? false);
            }
            items.Add(item);
            Trim(item.Kind);
            Save();
        }
        Changed?.Invoke();
        return item;
    }

    void Trim(HistoryKind kind)
    {
        var extra = items.Where(i => i.Kind == kind && !i.Pinned).OrderByDescending(i => i.Time).Skip(Math.Clamp(Limit(kind), 0, MaxPerKind)).ToList();
        foreach (var old in extra) Delete(old);
    }

    void Delete(HistoryItem item)
    {
        items.Remove(item);
        if (item.File != null && !items.Any(i => i.File == item.File)) try { System.IO.File.Delete(Path.Combine(dir, item.File)); } catch { }
    }

    public void Remove(string id)
    {
        lock (sync) { var item = items.FirstOrDefault(i => i.Id == id); if (item == null) return; Delete(item); Save(); }
        Changed?.Invoke();
    }

    public void TogglePin(string id)
    {
        lock (sync)
        {
            int at = items.FindIndex(i => i.Id == id);
            if (at < 0) return;
            items[at] = items[at] with { Pinned = !items[at].Pinned };
            Trim(items[at].Kind);
            Save();
        }
        Changed?.Invoke();
    }

    /// <summary>Applies a lowered limit right away.</summary>
    public void Enforce()
    {
        lock (sync) { Trim(HistoryKind.Text); Trim(HistoryKind.Image); Save(); }
        Changed?.Invoke();
    }

    public void Clear(HistoryKind kind)
    {
        lock (sync) { foreach (var item in items.Where(i => i.Kind == kind && !i.Pinned).ToList()) Delete(item); Save(); }
        Changed?.Invoke();
    }

    void Save()
    {
        string temp = index + ".tmp";
        System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(items, Protocol.Json));
        System.IO.File.Move(temp, index, true);
    }
}
