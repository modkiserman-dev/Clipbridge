using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Win32;

namespace ClipBridge;

public sealed class MainForm : Form
{
    const int WM_CLIPBOARDUPDATE = 0x031D;
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    readonly NotifyIcon tray = new() { Text = "ClipBridge", Visible = true };
    readonly Dictionary<string, (NavButton Button, Page Page)> pages = new();
    readonly bool startHidden;
    readonly System.Windows.Forms.Timer clipboardDebounce = new() { Interval = 300 };
    readonly Channel<Clip> outbox = Channel.CreateUnbounded<Clip>(new UnboundedChannelOptions { SingleReader = true });
    Panel banner = null!;
    Label bannerText = null!;
    FlowLayoutPanel bannerButtons = null!;
    Label sidebarStatus = null!;
    string currentPage = "home";
    uint ignoreSequence;
    int queued;
    bool exiting, dark;
    ReleaseInfo? available;
    /// <summary>The received file that the last notification is about; clicking it shows the file.</summary>
    string? toastFile;

    public Sync Sync { get; }
    public History History { get; }
    public AppSettings Settings { get; }
    public HistoryItem? Latest { get; private set; }
    public event Action? LatestChanged;
    /// <summary>Short text about automatic sending, shown on the home page.</summary>
    public string SendStatus { get; private set; } = "이 PC에서 복사하면 연결된 기기로 바로 보냅니다.";
    public event Action? SendStatusChanged;

    public MainForm(bool startHidden, bool justUpdated)
    {
        this.startHidden = startHidden;
        Settings = AppSettings.Load();
        FileTransfer.CustomFolder = Settings.DownloadFolder;
        History = new History(AppPaths.History) { Limit = k => k == HistoryKind.Text ? Settings.HistoryTexts : Settings.HistoryImages };
        DeviceState state;
        try { state = new DeviceState(AppPaths.Identity); }
        catch (Exception e)
        {
            // A damaged state file must not block the app forever; keep a copy and start fresh.
            string backup = AppPaths.Identity + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss");
            try { File.Move(AppPaths.Identity, backup); } catch { }
            MessageBox.Show("저장된 연결 정보를 읽지 못해 새로 시작합니다. 다른 기기와 다시 연결해 주세요.\n\n" + e.Message, "ClipBridge", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            state = new DeviceState(AppPaths.Identity);
        }
        Sync = new Sync(new NtfyRelay(() => state.Token), state);
        Latest = History.Items(HistoryKind.Image).Concat(History.Items(HistoryKind.Text)).OrderByDescending(i => i.Time).FirstOrDefault();

        Text = "ClipBridge";
        Icon = Theme.AppIcon();
        Font = Theme.Body;
        // Sizes are designed at 100% and scaled to the screen; the window never starts larger than the screen.
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        MinimumSize = new Size(Math.Min(Theme.Scale(760), area.Width), Math.Min(Theme.Scale(520), area.Height));
        ClientSize = Theme.Dim(1000, 700);
        Size = new Size(Math.Min(Width, area.Width * 9 / 10), Math.Min(Height, area.Height * 9 / 10));
        StartPosition = FormStartPosition.CenterScreen;

        dark = Theme.Resolve(Settings.ThemeMode);
        Theme.Use(dark);
        BuildLayout();
        BuildTray();
        EnableDrop(this);

        Sync.Received += OnReceived;
        Sync.HideNames = () => Settings.HideFiles;
        Sync.Receiving += text => OnUi(() => SetSendStatus(text));
        Sync.TransferChanged += () => OnUi(() => TransferChanged?.Invoke());
        Sync.StatusChanged += () => OnUi(UpdateStatus);
        History.Changed += () => OnUi(() =>
        {
            if (Latest != null && !History.Items(Latest.Kind).Any(i => i.Id == Latest.Id)) { Latest = null; LatestChanged?.Invoke(); }
        });
        clipboardDebounce.Tick += (_, _) => { clipboardDebounce.Stop(); CaptureClipboard(); };
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        UpdateStatus();
        AppSettings.RefreshStartupPath();
        _ = Task.Run(SendLoop);
        if (justUpdated) Shown += (_, _) => Toast("업데이트 완료", $"ClipBridge {Updater.Current}로 업데이트했습니다.");
    }

    /// <summary>Builds (or rebuilds after a theme change) everything inside the window.</summary>
    void BuildLayout()
    {
        SuspendLayout();
        foreach (Control c in Controls.Cast<Control>().ToList()) c.Dispose();
        Controls.Clear();
        pages.Clear();
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Theme.TitleBar(this);

        var content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background };
        // Tall enough for the buttons with room above and below; buttons sit on the same center line as the text.
        int bannerHeight = Theme.ControlHeight + Theme.Scale(24);
        banner = new Panel { Dock = DockStyle.Top, Height = bannerHeight, Visible = false, BackColor = Theme.AccentSoft, Padding = Theme.Pad(20, 0, 12, 0) };
        bannerText = new Label { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Text, Font = Theme.Body };
        bannerButtons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, BackColor = Theme.AccentSoft, Padding = new Padding(0, (bannerHeight - Theme.ControlHeight) / 2, 0, 0) };
        sidebarStatus = new Label { Dock = DockStyle.Bottom, Height = Math.Max(Theme.Scale(52), Theme.Small.Height * 2 + Theme.Scale(18)), Padding = Theme.Pad(22, 0, 8, 0), TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Small, ForeColor = Theme.Muted };

        var sidebar = new Panel { Dock = DockStyle.Left, Width = Theme.Scale(230), BackColor = Theme.Surface };
        sidebar.Paint += (_, e) => { using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height); };
        var nav = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = Theme.Pad(0, 8, 0, 0) };
        var brand = new Panel { Dock = DockStyle.Top, Height = Theme.Scale(76), BackColor = Theme.Surface };
        var logo = new PictureBox { Image = Theme.Logo(Theme.Scale(40)), SizeMode = PictureBoxSizeMode.Zoom, Size = Theme.Dim(40, 40), Location = Theme.At(20, 18) };
        var name = new Label { Text = "ClipBridge", AutoSize = true, Font = new Font("Times New Roman", 19f, FontStyle.Bold), ForeColor = Theme.Text, BackColor = Theme.Surface };
        // The name sits on the logo's center line, and the sidebar is made wide enough for it, whatever the screen's scale.
        var nameSize = name.PreferredSize;
        name.Location = new Point(logo.Right + Theme.Scale(8), logo.Top + (logo.Height - nameSize.Height) / 2);
        brand.Height = Math.Max(brand.Height, logo.Bottom + Theme.Scale(18));
        brand.Controls.Add(logo);
        brand.Controls.Add(name);
        sidebar.Controls.Add(nav);
        sidebar.Controls.Add(sidebarStatus);
        sidebar.Controls.Add(brand);

        var entries = new (string Key, string Icon, string Label, Page Page)[]
        {
            ("home", Theme.IconHome, "홈", new HomePage(this)),
            ("files", Theme.IconFolder, "파일 공유", new FilesPage(this)),
            ("history", Theme.IconHistory, "클립보드 기록", new HistoryPage(this)),
            ("settings", Theme.IconSettings, "설정", new SettingsPage(this)),
        };
        int sidebarWidth = Math.Max(sidebar.Width, name.Left + nameSize.Width + Theme.Scale(20));
        // Dock=Top stacks in reverse order of addition.
        foreach (var entry in entries.Reverse())
        {
            var button = new NavButton(entry.Icon, entry.Label);
            string key = entry.Key;
            button.Click += (_, _) => Navigate(key);
            nav.Controls.Add(button);
            pages[key] = (button, entry.Page);
            sidebarWidth = Math.Max(sidebarWidth, button.PreferredWidth);
            entry.Page.Visible = false;
            content.Controls.Add(entry.Page);
        }

        sidebar.Width = sidebarWidth;
        banner.Controls.Add(bannerText);
        banner.Controls.Add(bannerButtons);
        Controls.Add(content);
        Controls.Add(banner);
        Controls.Add(sidebar);
        ResumeLayout();
        Navigate(currentPage);
        UpdateStatus();
        if (available != null && Settings.SkippedVersion != available.Tag) ShowBanner(available);
    }

    /// <summary>Re-applies the theme setting (also called when Windows switches between light and dark).</summary>
    public void ApplyTheme()
    {
        bool want = Theme.Resolve(Settings.ThemeMode);
        if (want == dark) return;
        dark = want;
        Theme.Use(dark);
        Program.ApplyColorMode(dark);
        BuildLayout();
    }

    void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color) OnUi(ApplyTheme);
    }

    void BuildTray()
    {
        tray.Icon = Theme.TrayIcon();
        var menu = new ContextMenuStrip();
        menu.Items.Add("열기", null, (_, _) => ShowFromTray());
        menu.Items.Add("클립보드 기록", null, (_, _) => { ShowFromTray(); Navigate("history"); });
        menu.Items.Add("파일 보내기…", null, (_, _) => ChooseFilesToSend());
        menu.Items.Add("받은 파일 폴더 열기", null, (_, _) => FileTransfer.OpenFolder());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("종료", null, (_, _) => ExitApp());
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };
        tray.BalloonTipClicked += (_, _) =>
        {
            if (toastFile != null) FileTransfer.Reveal(toastFile); else ShowFromTray();
        };
    }

    public void Navigate(string key)
    {
        if (!pages.ContainsKey(key)) return;
        InfoPopup.CloseAll();
        currentPage = key;
        foreach (var (k, (button, page)) in pages)
        {
            bool active = k == key;
            button.Selected = active;
            page.Visible = active;
        }
        pages[key].Page.BringToFront();
        pages[key].Page.OnShown();
    }

    public void OnUi(Action action)
    {
        if (IsDisposed) return;
        try
        {
            if (!IsHandleCreated) { action(); return; }
            if (InvokeRequired) BeginInvoke(action); else action();
        }
        catch (InvalidOperationException) { }
    }

    void UpdateStatus()
    {
        sidebarStatus.Text = Sync.Status switch
        {
            SyncState.Online => "● 연결됨",
            SyncState.Connecting => "● 연결 중…",
            _ => "● 오프라인",
        } + $"\nv{Updater.Current}";
        sidebarStatus.ForeColor = Sync.Status switch { SyncState.Online => Theme.Online, SyncState.Connecting => Theme.Warning, _ => Theme.Danger };
        tray.Text = "ClipBridge · " + (Sync.Status == SyncState.Online ? "연결됨" : Sync.Status == SyncState.Connecting ? "연결 중" : "오프라인");
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.TitleBar(this);
    }

    protected override void SetVisibleCore(bool value)
    {
        // Start in the tray when launched with --minimized (Windows startup).
        if (startHidden && !IsHandleCreated) { CreateHandle(); value = false; OnStartup(); }
        base.SetVisibleCore(value);
    }

    bool started;
    void OnStartup()
    {
        if (started) return;
        started = true;
        AddClipboardFormatListener(Handle);
        ignoreSequence = WindowsClipboard.Sequence; // Do not send whatever was copied before the app started.
        Sync.Start();
        if (Settings.CheckUpdates) _ = CheckForUpdates(manual: false);
        FileTransfer.RegisterSendTo();
        // Later, not inside startup: showing the window for them must not happen while it is being created.
        BeginInvoke(SendQueuedFiles);
    }

    /// <summary>Files handed over from Explorer's "Send to" menu wait on the file sharing page for devices to be chosen.</summary>
    public void SendQueuedFiles()
    {
        var paths = FileTransfer.TakeQueued();
        if (paths.Count > 0) StageFiles(paths);
    }

    /// <summary>Files chosen for sending, waiting on the file sharing page until devices are chosen and 공유하기 is pressed.</summary>
    public List<string> StagedFiles { get; } = new();
    /// <summary>The devices files will be sent to. Kept while the app runs, so sending again goes to the same devices.</summary>
    public HashSet<string> SelectedDevices { get; } = new();
    public event Action? StagedChanged;

    /// <summary>Adds files to the waiting list and opens the file sharing page. Problems (folders, files that are too big) are shown together.</summary>
    public void StageFiles(IEnumerable<string> paths)
    {
        var problems = new List<string>();
        foreach (string path in paths)
        {
            try
            {
                string full = Path.GetFullPath(FileTransfer.Check(path, Protocol.MaxFileFor(Sync.State.Group.Server)).FullName);
                if (!StagedFiles.Contains(full, StringComparer.OrdinalIgnoreCase)) StagedFiles.Add(full);
            }
            catch (Exception e) { problems.Add(e.Message); }
        }
        ShowFromTray();
        Navigate("files");
        StagedChanged?.Invoke();
        if (problems.Count > 0)
            MessageBox.Show(this, string.Join("\n", problems.Distinct().Take(10)), "추가하지 못한 파일이 있습니다", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    public void UnstageFile(string path)
    {
        if (StagedFiles.Remove(path)) StagedChanged?.Invoke();
    }

    public void ClearStaged()
    {
        StagedFiles.Clear();
        StagedChanged?.Invoke();
    }

    /// <summary>Sends the waiting files to the chosen devices and empties the list. The chosen devices stay chosen.</summary>
    public void ShareStaged()
    {
        var to = Sync.State.Members.Select(m => m.Key).Where(SelectedDevices.Contains).ToList();
        if (StagedFiles.Count == 0 || to.Count == 0) return;
        var files = StagedFiles.ToList();
        StagedFiles.Clear();
        StagedChanged?.Invoke();
        SendFiles(files, to);
    }

    /// <summary>Queues files for the given devices (every device when null). Problems (folders, files that are too big) are shown together.</summary>
    public void SendFiles(IEnumerable<string> paths, IReadOnlyList<string>? to = null)
    {
        var problems = new List<string>();
        int count = 0;
        foreach (string path in paths)
        {
            try
            {
                var (mime, data, name, _) = FileTransfer.Read(path, Protocol.MaxFileFor(Sync.State.Group.Server));
                if (Sync.State.Members.Count == 0) throw new InvalidOperationException("연결된 기기가 없습니다.");
                // A large file stays on disk and is sent in parts (DataPath); a small one goes in one piece.
                Enqueue(new Clip(Guid.NewGuid().ToString(), Sync.State.DeviceId, Sync.State.Name, Crypto.Now, mime, data ?? Array.Empty<byte>(), name, data == null ? Path.GetFullPath(path) : null, to));
                count++;
            }
            catch (Exception e) { problems.Add(e.Message); }
        }
        if (problems.Count > 0)
            MessageBox.Show(Visible ? this : null, string.Join("\n", problems.Distinct().Take(10)), count > 0 ? $"{count}개는 보내고, 일부는 보내지 못했습니다" : "파일을 보내지 못했습니다", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    public void ChooseFilesToSend()
    {
        using var dialog = new OpenFileDialog { Title = "다른 기기로 보낼 파일", Multiselect = true, Filter = "모든 파일|*.*" };
        if (dialog.ShowDialog(Visible ? this : null) == DialogResult.OK) StageFiles(dialog.FileNames);
    }

    /// <summary>Lets files be dropped anywhere on the window, including controls added later.</summary>
    void EnableDrop(Control control)
    {
        control.AllowDrop = true;
        control.DragEnter += OnDragEnter;
        control.DragDrop += OnDragDrop;
        control.ControlAdded += (_, e) => { if (e.Control != null) EnableDrop(e.Control); };
        foreach (Control child in control.Controls) EnableDrop(child);
    }

    void OnDragEnter(object? sender, DragEventArgs e)
    {
        e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
    }

    void OnDragDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) BeginInvoke(() => StageFiles(files));
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        OnStartup();
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!exiting && e.CloseReason == CloseReason.UserClosing && Settings.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            if (!Settings.TrayHintShown)
            {
                Settings.TrayHintShown = true;
                Settings.Save();
                Toast("ClipBridge가 계속 실행 중입니다", "작업 표시줄 오른쪽 아이콘에서 다시 열거나 종료할 수 있습니다. 설정에서 바꿀 수 있습니다.");
            }
            return;
        }
        base.OnFormClosing(e);
    }

    public void ExitApp()
    {
        exiting = true;
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        outbox.Writer.TryComplete();
        if (IsHandleCreated) RemoveClipboardFormatListener(Handle);
        tray.Visible = false;
        tray.Dispose();
        try { Task.Run(async () => await Sync.DisposeAsync()).Wait(3000); } catch { }
        Sync.State.Dispose();
        base.OnFormClosed(e);
    }

    protected override void WndProc(ref System.Windows.Forms.Message m)
    {
        if (m.Msg == WM_CLIPBOARDUPDATE && WindowsClipboard.Sequence != ignoreSequence)
        {
            clipboardDebounce.Stop();
            clipboardDebounce.Start();
        }
        base.WndProc(ref m);
    }

    public void Toast(string title, string text, string? file = null)
    {
        toastFile = file;
        if (!Settings.ShowNotifications && title != "ClipBridge가 계속 실행 중입니다") return;
        tray.ShowBalloonTip(3000, title, text, ToolTipIcon.None);
    }

    public void ShowError(string title, Exception e) => MessageBox.Show(this, e.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    public void ShowAddDevice()
    {
        ShowFromTray();
        using var dialog = new AddDeviceDialog(this);
        dialog.ShowDialog(this);
    }

    public void ShowJoin()
    {
        if (Sync.State.Members.Count > 0 && MessageBox.Show(this, "다른 기기의 그룹으로 옮기면 지금 연결된 기기와의 연결이 끊깁니다. 계속할까요?", "다른 그룹에 참여", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        using var dialog = new JoinDialog(this);
        dialog.ShowDialog(this);
    }

    void Remember(Clip clip, string origin)
    {
        if (!Settings.SaveHistory || clip.IsFile) return;
        var item = History.Add(clip, origin);
        if (item != null) { Latest = item; LatestChanged?.Invoke(); }
    }

    async Task OnReceived(Clip clip, bool live)
    {
        var done = new TaskCompletionSource();
        OnUi(async () =>
        {
            try
            {
                if (clip.IsFile)
                {
                    // Files are saved, never put on the clipboard. Ones that arrived while this PC was off are saved too.
                    string path = FileTransfer.Save(clip);
                    AppPaths.WriteLog($"파일 저장: {path}");
                    Toast($"{clip.FromName}에서 파일 받음", (Settings.HideFiles ? "" : $"{Path.GetFileName(path)} · ") + "받은 파일 폴더에 저장했습니다. 눌러서 보기", path);
                    SetSendStatus($"{DateTime.Now:HH:mm:ss} 파일을 받았습니다" + (Settings.HideFiles ? "." : $": {Path.GetFileName(path)}"));
                    done.TrySetResult();
                    return;
                }
                Remember(clip, clip.FromName);
                if (live)
                {
                    await WindowsClipboard.Write(clip.Mime, clip.Data);
                    ignoreSequence = WindowsClipboard.Sequence;
                    Toast($"{clip.FromName}에서 받음", Protocol.IsImage(clip.Mime) ? "이미지가 클립보드에 복사되었습니다. Ctrl+V로 붙여넣으세요." : Preview(clip.AsText()));
                }
                done.TrySetResult();
            }
            catch (Exception e) { AppPaths.WriteLog("클립보드 반영 실패: " + e.Message); done.TrySetResult(); }
        });
        await done.Task;
    }

    static string Preview(string text)
    {
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length > 120 ? text[..120] + "…" : text;
    }

    void SetSendStatus(string text)
    {
        SendStatus = text;
        SendStatusChanged?.Invoke();
    }

    /// <summary>Reads what was just copied, keeps it in the history right away and queues it for sending.</summary>
    void CaptureClipboard()
    {
        uint sequence = WindowsClipboard.Sequence;
        if (sequence == ignoreSequence) return;
        ignoreSequence = sequence;
        // Passwords and the like, marked by the app that copied them, are not sent or kept in the history.
        if (Settings.SkipSensitive && WindowsClipboard.IsSensitive()) { SetSendStatus("민감한 내용(비밀번호 등)이라 보내지 않았습니다."); return; }
        (string Mime, byte[] Data)? content;
        try { content = WindowsClipboard.Read(); }
        catch (Exception e) { AppPaths.WriteLog("클립보드 읽기 실패: " + e.Message); return; }
        if (content == null) return;
        // Something just received from another device (re-set by a clipboard tool, for example) is not sent back.
        if (Sync.JustReceived(content.Value.Mime, content.Value.Data)) return;
        try { Protocol.ValidateContent(content.Value.Mime, content.Value.Data); }
        catch (Exception e) { SetSendStatus("보내지 않음: " + e.Message); return; }
        var clip = new Clip(Guid.NewGuid().ToString(), Sync.State.DeviceId, Sync.State.Name, Crypto.Now, content.Value.Mime, content.Value.Data);
        Remember(clip, "이 PC");
        Enqueue(clip);
    }

    void Enqueue(Clip clip)
    {
        if (Sync.State.Members.Count == 0) { SetSendStatus("연결된 기기가 없어 기록에만 저장했습니다."); return; }
        Interlocked.Increment(ref queued);
        outbox.Writer.TryWrite(clip);
    }

    volatile CancellationTokenSource? sendCancel;
    /// <summary>A large file started or stopped being sent or received.</summary>
    public event Action? TransferChanged;
    public bool TransferActive => sendCancel != null || Sync.ReceivingLarge;

    /// <summary>Stops the large file being sent and the one arriving now. Parts already uploaded expire on the server.</summary>
    public void CancelTransfer()
    {
        try { sendCancel?.Cancel(); } catch (ObjectDisposedException) { }
        Sync.CancelReceive();
    }

    /// <summary>Sends queued clips one after another, so nothing copied during a slow upload is lost.</summary>
    async Task SendLoop()
    {
        await foreach (var clip in outbox.Reader.ReadAllAsync())
        {
            int waiting = Volatile.Read(ref queued) - 1;
            string kind = clip.IsFile ? "파일" : Protocol.IsImage(clip.Mime) ? "이미지" : "텍스트";
            OnUi(() => SetSendStatus($"{kind} 보내는 중…" + (waiting > 0 ? $" (대기 {waiting}개)" : "")));
            Exception? error = null;
            bool cancelled = false;
            using var cancel = clip.DataPath != null ? new CancellationTokenSource() : null;
            if (cancel != null) { sendCancel = cancel; OnUi(() => TransferChanged?.Invoke()); }
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (clip.DataPath != null)
                        await Sync.SendFile(clip.DataPath, clip.Mime, clip.FileName!, clip.Id,
                            new Progress<string>(p => OnUi(() => { if (!cancel!.IsCancellationRequested) SetSendStatus($"파일 보내는 중… {(Settings.HideFiles ? "" : clip.FileName + " ")}({p})" + (waiting > 0 ? $" (대기 {waiting}개)" : "")); })), cancel!.Token, clip.To);
                    else await Sync.Send(clip.Mime, clip.Data, default, clip.Id, clip.FileName, clip.To);
                    error = null;
                    break;
                }
                catch (OperationCanceledException) when (cancel?.IsCancellationRequested == true) { cancelled = true; error = null; break; }
                catch (Exception e)
                {
                    error = e;
                    AppPaths.WriteLog("보내기 실패: " + e.Message);
                    try { await Task.Delay(TimeSpan.FromSeconds(2 + attempt * 3), cancel?.Token ?? default); }
                    catch (OperationCanceledException) { cancelled = true; error = null; break; }
                }
            }
            if (cancel != null) { sendCancel = null; OnUi(() => TransferChanged?.Invoke()); }
            Interlocked.Decrement(ref queued);
            if (cancelled) AppPaths.WriteLog("큰 파일 보내기를 취소했습니다.");
            string where = clip.To == null ? "" : $" ({clip.To.Count}대)";
            OnUi(() => SetSendStatus(cancelled ? "파일 보내기를 취소했습니다" + (Settings.HideFiles ? "." : $": {clip.FileName}") : error == null ? $"{DateTime.Now:HH:mm:ss} {kind}을(를) 보냈습니다{where}." : "보내지 못했습니다: " + error.Message));
        }
    }

    public async Task CopyItem(HistoryItem item)
    {
        try
        {
            if (item.Kind == HistoryKind.Image) await WindowsClipboard.Write(History.ImageMime(item), await File.ReadAllBytesAsync(History.ImagePath(item)));
            else await WindowsClipboard.Write("text/plain", System.Text.Encoding.UTF8.GetBytes(item.Text ?? ""));
            ignoreSequence = WindowsClipboard.Sequence;
            Toast("복사했습니다", "Ctrl+V로 붙여넣으세요.");
        }
        catch (Exception e) { ShowError("복사하지 못했습니다", e); }
    }

    public async Task ResendItem(HistoryItem item)
    {
        try
        {
            byte[] data = item.Kind == HistoryKind.Image ? await File.ReadAllBytesAsync(History.ImagePath(item)) : System.Text.Encoding.UTF8.GetBytes(item.Text ?? "");
            string mime = item.Kind == HistoryKind.Image ? History.ImageMime(item) : "text/plain";
            if (Sync.State.Members.Count == 0) { ShowError("보내지 못했습니다", new InvalidOperationException("연결된 기기가 없습니다.")); return; }
            Enqueue(new Clip(Guid.NewGuid().ToString(), Sync.State.DeviceId, Sync.State.Name, Crypto.Now, mime, data));
        }
        catch (Exception e) { ShowError("보내지 못했습니다", e); }
    }

    public async Task CheckForUpdates(bool manual)
    {
        try
        {
            var release = await Updater.Check(default);
            if (release == null) { if (manual) MessageBox.Show(this, $"최신 버전({Updater.Current})을 사용 중입니다.", "업데이트 확인", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (!manual && Settings.SkippedVersion == release.Tag) return;
            available = release;
            ShowBanner(release);
            if (!Visible) Toast("새 버전이 있습니다", $"ClipBridge {release.Version}을(를) 설치할 수 있습니다.");
        }
        catch (Exception e)
        {
            if (manual) ShowError("업데이트를 확인하지 못했습니다", e);
            else AppPaths.WriteLog("업데이트 확인 실패: " + e.Message);
        }
    }

    void ShowBanner(ReleaseInfo release)
    {
        bannerText.Text = $"새 버전 {release.Version}이(가) 있습니다.";
        bannerButtons.Controls.Clear();
        var install = new FlatButton("지금 업데이트", primary: true);
        var notes = new FlatButton("변경 내용");
        var later = new FlatButton("건너뛰기");
        install.Click += async (_, _) =>
        {
            install.Enabled = false;
            try
            {
                await Updater.Install(release, new Progress<int>(p => bannerText.Text = $"새 버전을 내려받는 중… {p}%"), default);
                ExitApp();
            }
            catch (Exception e)
            {
                install.Enabled = true;
                bannerText.Text = $"새 버전 {release.Version}이(가) 있습니다.";
                if (MessageBox.Show(this, e.Message + "\n\n릴리스 페이지에서 직접 내려받을까요?", "업데이트하지 못했습니다", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) OpenUrl(release.Page);
            }
        };
        notes.Click += (_, _) => OpenUrl(release.Page);
        later.Click += (_, _) => { Settings.SkippedVersion = release.Tag; Settings.Save(); banner.Visible = false; };
        bannerButtons.Controls.AddRange(new Control[] { install, notes, later });
        banner.Visible = true;
    }
}
