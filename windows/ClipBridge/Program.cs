namespace ClipBridge;

static class Program
{
    const string MutexName = @"Local\ClipBridge.Desktop";
    const string ActivateName = @"Local\ClipBridge.Activate";
    const string SendName = @"Local\ClipBridge.SendFiles";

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
        // Started from Explorer's "Send to" menu: the files follow --send.
        int send = Array.IndexOf(args, "--send");
        var sendPaths = send >= 0 ? args.Skip(send + 1).Where(a => !a.StartsWith("--")).ToList() : new List<string>();
        using var mutex = new Mutex(false, MutexName);
        bool owned;
        try { owned = mutex.WaitOne(updated ? TimeSpan.FromSeconds(20) : TimeSpan.Zero); }
        catch (AbandonedMutexException) { owned = true; }
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateName);
        using var sendFiles = new EventWaitHandle(false, EventResetMode.AutoReset, SendName);
        if (sendPaths.Count > 0) FileTransfer.Queue(sendPaths);
        if (!owned)
        {
            // Hand the files to the running app, or bring its window to the front instead of starting twice.
            if (sendPaths.Count > 0) sendFiles.Set(); else activate.Set();
            return 0;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppPaths.WriteLog("예기치 못한 오류: " + e.ExceptionObject);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => AppPaths.WriteLog("화면 오류: " + e.Exception);
        try
        {
            Updater.CleanupOld();
            Updater.RefreshShellIcon(flush: updated);
            ApplicationConfiguration.Initialize();
            ApplyColorMode(Theme.Resolve(AppSettings.Load().ThemeMode));
            using var form = new MainForm(startHidden: args.Contains("--minimized") || sendPaths.Count > 0, justUpdated: updated);
            var listener = new Thread(() =>
            {
                var handles = new WaitHandle[] { activate, sendFiles };
                while (true)
                {
                    int which = WaitHandle.WaitAny(handles);
                    if (form.IsDisposed) return;
                    try { form.BeginInvoke(which == 0 ? form.ShowFromTray : form.SendQueuedFiles); } catch { return; }
                }
            }) { IsBackground = true, Name = "ClipBridge activation" };
            listener.Start();
            // CI only: saves pictures of the pages to check the layout, then quits.
            int shots = Array.IndexOf(args, "--screenshots");
            if (shots >= 0 && shots + 1 < args.Length) form.Shown += async (_, _) => { await form.CaptureScreens(args[shots + 1]); form.ExitApp(); };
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
