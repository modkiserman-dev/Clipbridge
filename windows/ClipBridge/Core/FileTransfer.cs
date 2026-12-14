using System.Runtime.InteropServices;

namespace ClipBridge;

/// <summary>Saving received files, reading files to send, and the Explorer "Send to" shortcut.</summary>
public static class FileTransfer
{
    /// <summary>Where received files go: the folder chosen in the settings, otherwise Downloads\ClipBridge.</summary>
    public static string Folder => string.IsNullOrWhiteSpace(CustomFolder) ? DefaultFolder : CustomFolder;

    public static string DefaultFolder => Path.Combine(DownloadsFolder(), "ClipBridge");

    /// <summary>The folder chosen in the settings, or null.</summary>
    public static string? CustomFolder { get; set; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    static string DownloadsFolder()
    {
        try
        {
            if (OperatingSystem.IsWindows() && SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var p) == 0)
            {
                try { string? s = Marshal.PtrToStringUni(p); if (!string.IsNullOrEmpty(s)) return s; }
                finally { Marshal.FreeCoTaskMem(p); }
            }
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    /// <summary>
    /// Saves a received file under a name that does not overwrite anything, and returns its path.
    /// A large file that arrived in parts is moved from its temporary place instead of written again.
    /// </summary>
    public static string Save(Clip clip, string? folder = null)
    {
        folder ??= Folder;
        Directory.CreateDirectory(folder);
        string name = Protocol.CleanFileName(clip.FileName);
        string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
        string path = Path.Combine(folder, name);
        for (int n = 2; ; n++)
        {
            try
            {
                if (clip.DataPath != null) File.Move(clip.DataPath, path, overwrite: false);
                else using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) stream.Write(clip.Data);
                return path;
            }
            catch (IOException) when (File.Exists(path) && n < 1000) { path = Path.Combine(folder, $"{stem} ({n}){ext}"); }
        }
    }

    public static string Megabytes(long bytes) => $"{bytes / 1048576.0:0.#} MB";

    /// <summary>
    /// Reads a file to send. Throws with a readable message when it is a folder, empty or over <paramref name="max"/>.
    /// Files over <see cref="Protocol.MaxData"/> are not read into memory: Data is null and they are sent in parts from disk.
    /// </summary>
    public static (string Mime, byte[]? Data, string Name, long Length) Read(string path, long max)
    {
        var info = Check(path, max);
        return (MimeFor(info.Name), info.Length <= Protocol.MaxData ? File.ReadAllBytes(path) : null, Protocol.CleanFileName(info.Name), info.Length);
    }

    /// <summary>Checks that a file can be sent (exists, not a folder, not empty, within the size limit) without reading it.</summary>
    public static FileInfo Check(string path, long max)
    {
        if (Directory.Exists(path)) throw new InvalidDataException($"{Path.GetFileName(path)}: 폴더는 보낼 수 없습니다.");
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException($"{info.Name}: 파일을 찾지 못했습니다.");
        if (info.Length == 0) throw new InvalidDataException($"{info.Name}: 빈 파일입니다.");
        if (info.Length > max)
            throw new InvalidDataException($"{info.Name}: {Megabytes(info.Length)}라서 보낼 수 없습니다. 최대 {Megabytes(max)}입니다." +
                (max == Protocol.MaxData ? " 개인 중계 서버를 쓰면 500 MB까지 보낼 수 있습니다." : ""));
        return info;
    }

    static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf", [".txt"] = "text/plain", [".csv"] = "text/csv", [".json"] = "application/json",
        [".zip"] = "application/zip", [".7z"] = "application/x-7z-compressed", [".hwp"] = "application/x-hwp", [".hwpx"] = "application/hwp+zip",
        [".doc"] = "application/msword", [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xls"] = "application/vnd.ms-excel", [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".ppt"] = "application/vnd.ms-powerpoint", [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".webp"] = "image/webp", [".heic"] = "image/heic",
        [".mp3"] = "audio/mpeg", [".m4a"] = "audio/mp4", [".mp4"] = "video/mp4", [".mov"] = "video/quicktime", [".apk"] = "application/vnd.android.package-archive",
    };

    public static string MimeFor(string name) => Types.TryGetValue(Path.GetExtension(name), out var t) ? t : "application/octet-stream";

    /// <summary>Opens Explorer with the file selected.</summary>
    public static void Reveal(string path)
    {
        try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { }
    }

    public static void OpenFolder()
    {
        try { Directory.CreateDirectory(Folder); System.Diagnostics.Process.Start("explorer.exe", $"\"{Folder}\""); } catch { }
    }

    /// <summary>Adds (or refreshes) "ClipBridge" in Explorer's right-click "Send to" menu.</summary>
    public static void RegisterSendTo()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            string? exe = Environment.ProcessPath;
            if (exe == null) return;
            string link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), "ClipBridge.lnk");
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            object shell = Activator.CreateInstance(shellType)!;
            try
            {
                object shortcut = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { link })!;
                try
                {
                    var t = shortcut.GetType();
                    t.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { exe });
                    t.InvokeMember("Arguments", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { "--send" });
                    t.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { exe + ",0" });
                    t.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { "연결된 기기로 파일 보내기" });
                    t.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);
                }
                finally { Marshal.FinalReleaseComObject(shortcut); }
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
        catch (Exception e) { AppPaths.WriteLog("'보내기' 메뉴 등록 실패: " + e.Message); }
    }

    /// <summary>Paths handed over by a second ClipBridge started from the "Send to" menu.</summary>
    public static string PendingFile => Path.Combine(AppPaths.Root, "send-queue.txt");

    public static void Queue(IEnumerable<string> paths)
    {
        Directory.CreateDirectory(AppPaths.Root);
        for (int i = 0; i < 20; i++)
        {
            try { File.AppendAllLines(PendingFile, paths); return; }
            catch (IOException) { Thread.Sleep(100); }
        }
    }

    public static List<string> TakeQueued()
    {
        for (int i = 0; i < 20; i++)
        {
            try
            {
                if (!File.Exists(PendingFile)) return new();
                var lines = File.ReadAllLines(PendingFile).Where(l => l.Trim().Length > 0).ToList();
                File.Delete(PendingFile);
                return lines;
            }
            catch (IOException) { Thread.Sleep(100); }
        }
        return new();
    }
}
