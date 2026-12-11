using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace ClipBridge;

public sealed record ReleaseInfo(Version Version, string Tag, string Notes, string Page, string? ExeUrl, string? SumsUrl);

/// <summary>Checks GitHub Releases for a newer version and replaces the running exe in place.</summary>
public static class Updater
{
    public const string Repository = "modkiserman-dev/Clipbridge";
    public static string ReleasesPage => $"https://github.com/{Repository}/releases/latest";
    public static string ApkDownload => $"https://github.com/{Repository}/releases/latest/download/ClipBridge.apk";

    public static Version Current
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    static HttpClient Client()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ClipBridge/" + Current);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    public static bool TryParseTag(string tag, out Version version)
    {
        version = new Version(0, 0, 0);
        string t = tag.TrimStart('v', 'V');
        int dash = t.IndexOf('-');
        if (dash >= 0) return false; // Pre-releases are not offered.
        if (!Version.TryParse(t, out var v)) return false;
        version = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        return true;
    }

    /// <summary>Returns the latest release if it is newer than this build, otherwise null.</summary>
    public static async Task<ReleaseInfo?> Check(CancellationToken cancellation)
    {
        using var http = Client();
        using var doc = JsonDocument.Parse(await http.GetStringAsync($"https://api.github.com/repos/{Repository}/releases/latest", cancellation));
        var root = doc.RootElement;
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!TryParseTag(tag, out var version) || version <= Current) return null;
        string? exe = null, sums = null;
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            string name = asset.GetProperty("name").GetString() ?? "";
            string url = asset.GetProperty("browser_download_url").GetString() ?? "";
            if (name.Equals("ClipBridge.exe", StringComparison.OrdinalIgnoreCase)) exe = url;
            if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) sums = url;
        }
        return new ReleaseInfo(version, tag, root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "", root.GetProperty("html_url").GetString() ?? ReleasesPage, exe, sums);
    }

    /// <summary>Downloads, verifies and swaps in the new exe, then starts it. The caller should exit right after.</summary>
    public static async Task Install(ReleaseInfo release, IProgress<int>? progress, CancellationToken cancellation)
    {
        if (release.ExeUrl == null || release.SumsUrl == null) throw new InvalidOperationException("이 릴리스에는 Windows 실행 파일이 없습니다.");
        string current = Environment.ProcessPath ?? throw new InvalidOperationException("실행 파일 위치를 알 수 없습니다.");
        using var http = Client();
        string sums = await http.GetStringAsync(release.SumsUrl, cancellation);
        string? expected = sums.Split('\n').Select(l => l.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length == 2 && p[1].TrimStart('*') == "ClipBridge.exe").Select(p => p[0].ToLowerInvariant()).FirstOrDefault();
        if (expected == null) throw new InvalidDataException("업데이트 검증 정보가 없습니다.");

        Directory.CreateDirectory(AppPaths.Updates);
        string download = Path.Combine(AppPaths.Updates, $"ClipBridge-{release.Version}.exe");
        using (var response = await http.GetAsync(release.ExeUrl, HttpCompletionOption.ResponseHeadersRead, cancellation))
        {
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? 0;
            await using var input = await response.Content.ReadAsStreamAsync(cancellation);
            await using var output = File.Create(download);
            byte[] buffer = new byte[81920];
            long done = 0;
            int n;
            while ((n = await input.ReadAsync(buffer, cancellation)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, n), cancellation);
                done += n;
                if (total > 0) progress?.Report((int)(done * 100 / total));
            }
        }
        string actual;
        using (var s = File.OpenRead(download)) actual = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
        if (actual != expected) { File.Delete(download); throw new CryptographicException("내려받은 업데이트의 무결성 검사에 실패했습니다."); }

        // Windows allows renaming a running exe, so the new file can take its place right away.
        string old = current + ".old";
        if (File.Exists(old)) File.Delete(old);
        File.Move(current, old);
        try { File.Copy(download, current); }
        catch { File.Move(old, current); throw; }
        try { File.Delete(download); } catch { }
        Process.Start(new ProcessStartInfo(current, "--updated") { UseShellExecute = false });
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern void SHChangeNotify(int eventId, uint flags, string? item1, IntPtr item2);

    /// <summary>After an update, tells Explorer to redraw this exe's icon instead of showing the cached old one.</summary>
    public static void RefreshShellIcon(bool flush)
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (exe != null) SHChangeNotify(0x00002000 /* SHCNE_UPDATEITEM */, 0x0005 /* SHCNF_PATHW */, exe, IntPtr.Zero);
            if (flush) SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0x1000 /* SHCNF_FLUSH */, null, IntPtr.Zero);
        }
        catch (Exception e) { AppPaths.WriteLog("아이콘 새로 고침 실패: " + e.Message); }
    }

    public static void CleanupOld()
    {
        string? current = Environment.ProcessPath;
        if (current == null) return;
        string old = current + ".old";
        if (!File.Exists(old)) return;
        Task.Run(async () =>
        {
            for (int i = 0; i < 20; i++)
            {
                try { File.Delete(old); return; } catch { await Task.Delay(1000); }
            }
        });
    }
}
