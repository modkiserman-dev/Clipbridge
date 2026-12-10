namespace ClipBridge;

public static class AppPaths
{
    public static string Root { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipBridge");
    public static string Identity => Path.Combine(Root, "identity-v3.dat");
    public static string Settings => Path.Combine(Root, "settings.json");
    public static string History => Path.Combine(Root, "history");
    public static string Bin => Path.Combine(Root, "bin");
    public static string Updates => Path.Combine(Root, "updates");
    public static string Log => Path.Combine(Root, "logs", "status.log");

    public static void WriteLog(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Log)!);
            var info = new FileInfo(Log);
            if (info.Exists && info.Length > 512 * 1024) File.Move(Log, Log + ".1", true);
            File.AppendAllText(Log, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch { }
    }
}
