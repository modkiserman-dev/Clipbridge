namespace ClipBridge;

static class Program
{
    const string MutexName = @"Local\ClipBridge.Desktop";
    const string ActivateName = @"Local\ClipBridge.Activate";

    [STAThread]
    static int Main(string[] args)
    {
        int selfTest = Array.IndexOf(args, "--self-test");
        if (selfTest >= 0)
        {
            string output = selfTest + 1 < args.Length ? args[selfTest + 1] : Path.Combine(AppContext.BaseDirectory, "self-test-results.txt");
            return SelfTest.Run(output).GetAwaiter().GetResult();
        }

        bool updated = args.Contains("--updated");
        using var mutex = new Mutex(false, MutexName);
        bool owned;
        try { owned = mutex.WaitOne(updated ? TimeSpan.FromSeconds(20) : TimeSpan.Zero); }
        catch (AbandonedMutexException) { owned = true; }
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateName);
        if (!owned)
        {
            activate.Set(); // Bring the running window to the front instead of starting twice.
            return 0;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppPaths.WriteLog("예기치 못한 오류: " + e.ExceptionObject);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => AppPaths.WriteLog("화면 오류: " + e.Exception);
        try
        {
            Updater.CleanupOld();
            ApplicationConfiguration.Initialize();
            ApplyColorMode(Theme.Resolve(AppSettings.Load().ThemeMode));
            using var form = new MainForm(startHidden: args.Contains("--minimized"), justUpdated: updated);
            var listener = new Thread(() =>
            {
                while (activate.WaitOne())
                {
                    if (form.IsDisposed) return;
                    try { form.BeginInvoke(form.ShowFromTray); } catch { return; }
                }
            }) { IsBackground = true, Name = "ClipBridge activation" };
            listener.Start();
            Application.Run(form);
            return 0;
        }
        catch (Exception e)
        {
            AppPaths.WriteLog("시작 실패: " + e);
            MessageBox.Show("ClipBridge를 시작하지 못했습니다.\n\n" + e.Message + "\n\n자세한 내용: " + AppPaths.Log, "ClipBridge", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        finally { mutex.ReleaseMutex(); }
    }

    /// <summary>Lets standard controls (scroll bars, menus, text boxes) follow the app's light or dark palette.</summary>
    public static void ApplyColorMode(bool dark)
    {
        try { Application.SetColorMode(dark ? SystemColorMode.Dark : SystemColorMode.Classic); }
        catch (Exception e) { AppPaths.WriteLog("화면 모드 설정 실패: " + e.Message); }
    }
}
