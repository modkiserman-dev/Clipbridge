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
        try
        {
            Updater.CleanupOld();
            ApplicationConfiguration.Initialize();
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
        finally { mutex.ReleaseMutex(); }
    }
}
