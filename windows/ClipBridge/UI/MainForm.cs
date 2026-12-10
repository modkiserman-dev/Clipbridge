using System.Diagnostics;

namespace ClipBridge;

public sealed class MainForm : Form
{
    const int WM_CLIPBOARDUPDATE = 0x031D;
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    readonly NotifyIcon tray = new() { Text = "ClipBridge", Visible = true };
    readonly Panel content = new() { Dock = DockStyle.Fill, BackColor = Theme.Background };
    readonly Panel banner = new() { Dock = DockStyle.Top, Height = 48, Visible = false, BackColor = Theme.AccentSoft, Padding = new Padding(20, 0, 12, 0) };
    readonly Label bannerText = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Text, Font = Theme.Body };
    readonly FlowLayoutPanel bannerButtons = new() { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, BackColor = Theme.AccentSoft, Padding = new Padding(0, 8, 0, 0) };
    readonly Label sidebarStatus = new() { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(22, 0, 8, 0), TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Small, ForeColor = Theme.Muted };
    readonly Dictionary<string, (NavButton Button, Page Page)> pages = new();
    readonly bool startHidden;
    readonly System.Windows.Forms.Timer clipboardDebounce = new() { Interval = 350 };
    uint ignoreSequence;
    bool exiting, sending;
    ReleaseInfo? available;
    HomePage? home;

    public Sync Sync { get; }
    public History History { get; }
    public AppSettings Settings { get; }
    public HistoryItem? Latest { get; private set; }
    public event Action? LatestChanged;

    public MainForm(bool startHidden, bool justUpdated)
    {
        this.startHidden = startHidden;
        Settings = AppSettings.Load();
        History = new History(AppPaths.History);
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
        Sync = new Sync(new NtfyRelay(), state);
        Latest = History.Items(HistoryKind.Image).Concat(History.Items(HistoryKind.Text)).OrderByDescending(i => i.Time).FirstOrDefault();

        Text = "ClipBridge";
        Icon = Theme.AppIcon();
        Font = Theme.Body;
        BackColor = Theme.Background;
        ClientSize = new Size(1000, 700);
        MinimumSize = new Size(760, 520);
        StartPosition = FormStartPosition.CenterScreen;

        BuildLayout();
        BuildTray();

        Sync.Received += OnReceived;
        Sync.StatusChanged += () => OnUi(UpdateStatus);
        History.Changed += () => OnUi(() =>
        {
            if (Latest != null && !History.Items(Latest.Kind).Any(i => i.Id == Latest.Id)) { Latest = null; LatestChanged?.Invoke(); }
        });
        clipboardDebounce.Tick += async (_, _) => { clipboardDebounce.Stop(); await AutoSend(); };
        UpdateStatus();
        AppSettings.RefreshStartupPath();
        if (justUpdated) Shown += (_, _) => Toast("업데이트 완료", $"ClipBridge {Updater.Current}로 업데이트했습니다.");
    }

    void BuildLayout()
    {
        var sidebar = new Panel { Dock = DockStyle.Left, Width = 230, BackColor = Theme.Surface };
        sidebar.Paint += (_, e) => { using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height); };
        var nav = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(0, 8, 0, 0) };
        var brand = new Label { Text = "ClipBridge", Dock = DockStyle.Top, Height = 64, Font = new Font(Theme.FontName, 15f, FontStyle.Bold), ForeColor = Theme.Text, Padding = new Padding(20, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft, Image = new Bitmap(Theme.AppIcon().ToBitmap(), 28, 28), ImageAlign = ContentAlignment.MiddleLeft };
        brand.Text = "      ClipBridge";
        sidebar.Controls.Add(nav);
        sidebar.Controls.Add(sidebarStatus);
        sidebar.Controls.Add(brand);

        home = new HomePage(this);
        var entries = new (string Key, string Icon, string Label, Page Page)[]
        {
            ("home", Theme.IconHome, "홈", home),
            ("devices", Theme.IconDevices, "기기", new DevicesPage(this)),
            ("history", Theme.IconHistory, "클립보드 기록", new HistoryPage(this)),
            ("settings", Theme.IconSettings, "설정", new SettingsPage(this)),
        };
        // Dock=Top stacks in reverse order of addition.
        foreach (var entry in entries.Reverse())
        {
            var button = new NavButton(entry.Icon, entry.Label);
            string key = entry.Key;
            button.Click += (_, _) => Navigate(key);
            nav.Controls.Add(button);
            pages[key] = (button, entry.Page);
            entry.Page.Visible = false;
            content.Controls.Add(entry.Page);
        }

        banner.Controls.Add(bannerText);
        banner.Controls.Add(bannerButtons);
        Controls.Add(content);
        Controls.Add(banner);
        Controls.Add(sidebar);
        Navigate("home");
    }

    void BuildTray()
    {
        tray.Icon = Theme.TrayIcon();
        var menu = new ContextMenuStrip();
        menu.Items.Add("열기", null, (_, _) => ShowFromTray());
        menu.Items.Add("현재 클립보드 보내기", null, async (_, _) => await SendClipboard());
        menu.Items.Add("클립보드 기록", null, (_, _) => { ShowFromTray(); Navigate("history"); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("종료", null, (_, _) => ExitApp());
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };
        tray.BalloonTipClicked += (_, _) => ShowFromTray();
    }

    public void Navigate(string key)
    {
        if (!pages.ContainsKey(key)) return;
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
        Sync.Start();
        if (Settings.CheckUpdates) _ = CheckForUpdates(manual: false);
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
        if (IsHandleCreated) RemoveClipboardFormatListener(Handle);
        tray.Visible = false;
        tray.Dispose();
        try { Task.Run(async () => await Sync.DisposeAsync()).Wait(3000); } catch { }
        Sync.State.Dispose();
        base.OnFormClosed(e);
    }

    protected override void WndProc(ref System.Windows.Forms.Message m)
    {
        if (m.Msg == WM_CLIPBOARDUPDATE && Settings.AutoSendPcClipboard && WindowsClipboard.Sequence != ignoreSequence)
        {
            clipboardDebounce.Stop();
            clipboardDebounce.Start();
        }
        base.WndProc(ref m);
    }

    public void Toast(string title, string text)
    {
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
        Navigate("devices");
        using var dialog = new AddDeviceDialog(this);
        dialog.ShowDialog(this);
    }

    public void ShowJoin()
    {
        if (Sync.State.Members.Count > 0 && MessageBox.Show(this, "다른 기기의 그룹으로 옮기면 지금 연결된 기기와의 연결이 끊깁니다. 계속할까요?", "다른 그룹에 참여", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        using var dialog = new JoinDialog(this);
        dialog.ShowDialog(this);
    }

    public void SyncAutoSendToggle() => home?.SetAutoSend(Settings.AutoSendPcClipboard);

    void Remember(Clip clip, string origin)
    {
        if (!Settings.SaveHistory) return;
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
                Remember(clip, clip.FromName);
                if (live)
                {
                    await WindowsClipboard.Write(clip.Mime, clip.Data);
                    ignoreSequence = WindowsClipboard.Sequence;
                    Toast($"{clip.FromName}에서 받음", clip.Mime == "image/png" ? "이미지가 클립보드에 복사되었습니다. Ctrl+V로 붙여넣으세요." : Preview(clip.AsText()));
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

    async Task AutoSend()
    {
        if (!Settings.AutoSendPcClipboard || WindowsClipboard.Sequence == ignoreSequence) return;
        await SendClipboard(quiet: true);
    }

    public async Task SendClipboard(bool quiet = false)
    {
        if (sending) return;
        sending = true;
        try
        {
            ignoreSequence = WindowsClipboard.Sequence;
            var content = WindowsClipboard.Read();
            if (content == null) { if (!quiet) home?.SetSendResult("클립보드에 텍스트나 이미지가 없습니다."); return; }
            if (Sync.State.Members.Count == 0 && !quiet) home?.SetSendResult("연결된 기기가 없어 보낼 곳이 없습니다. 먼저 기기를 추가해 주세요.");
            home?.SetSendResult("보내는 중…");
            var clip = await Sync.Send(content.Value.Mime, content.Value.Data);
            Remember(clip, "이 PC");
            home?.SetSendResult($"{DateTime.Now:HH:mm:ss} 보냈습니다 ({(clip.Mime == "image/png" ? "이미지" : "텍스트")}).");
        }
        catch (Exception e)
        {
            home?.SetSendResult("보내지 못했습니다: " + e.Message);
            if (quiet) AppPaths.WriteLog("자동 보내기 실패: " + e.Message);
        }
        finally { sending = false; }
    }

    public async Task CopyItem(HistoryItem item)
    {
        try
        {
            if (item.Kind == HistoryKind.Image) await WindowsClipboard.Write("image/png", await File.ReadAllBytesAsync(History.ImagePath(item)));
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
            await Sync.Send(item.Kind == HistoryKind.Image ? "image/png" : "text/plain", data);
            Toast("보냈습니다", "연결된 기기로 보냈습니다.");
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
