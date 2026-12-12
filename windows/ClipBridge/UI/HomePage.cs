namespace ClipBridge;

class HomePage : Page
{
    readonly MainForm shell;
    readonly Label dot = new() { Text = "●", AutoSize = true, Font = new Font(Theme.FontName, 14f), Margin = new Padding(0, 0, 4, 0) };
    readonly Label status = new() { AutoSize = true, Font = Theme.Subtitle, ForeColor = Theme.Text, Margin = new Padding(0, 3, 0, 0) };
    readonly Label summary;
    readonly Label sendStatus;
    readonly FlowLayoutPanel deviceTiles = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = new Padding(0, 4, 0, 4), BackColor = Theme.Surface };
    readonly System.Windows.Forms.Timer refresh = new() { Interval = 30_000 };
    readonly Card startCard;
    readonly PictureBox preview = new() { SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(360, 200), Visible = false, Margin = new Padding(0, 4, 0, 8), BackColor = Theme.Surface };
    readonly Label latestText;
    readonly Label latestMeta;
    readonly FlatButton copyLatest = new("다시 복사") { Visible = false };
    readonly FlatButton reconnect = new(Theme.IconRefresh) { Font = Theme.Icons, Padding = new Padding(8, 5, 8, 5), Margin = Padding.Empty };
    readonly ToolTip tips = new();
    HistoryItem? latest;

    public HomePage(MainForm shell) : base("홈")
    {
        this.shell = shell;
        var (statusCard, statusBody) = NewCard();
        // Status on the left, refresh button in the top-right corner of the card.
        var title = Row(dot, status);
        title.Margin = Padding.Empty;
        var header = new Panel { BackColor = Theme.Surface, Margin = Padding.Empty, Height = Math.Max(title.PreferredSize.Height, reconnect.PreferredSize.Height) };
        title.Location = new Point(0, (header.Height - title.PreferredSize.Height) / 2);
        header.Controls.Add(title);
        header.Controls.Add(reconnect);
        header.Resize += (_, _) => reconnect.Location = new Point(header.ClientSize.Width - reconnect.Width, (header.Height - reconnect.Height) / 2);
        statusBody.SizeChanged += (_, _) => header.Width = statusBody.ClientSize.Width;
        statusBody.Controls.Add(header);
        tips.SetToolTip(reconnect, "연결 새로고침");
        reconnect.Click += async (_, _) =>
        {
            // Briefly disabled so repeated clicks do not hit the relay server's request limit.
            reconnect.Enabled = false;
            shell.Sync.Reconnect();
            RefreshStatus();
            await Task.Delay(5000);
            if (!IsDisposed) reconnect.Enabled = true;
        };
        summary = Caption("", Theme.Body, Theme.Muted);
        statusBody.Controls.Add(summary);
        statusBody.Controls.Add(deviceTiles);
        sendStatus = Caption("", Theme.Small, Theme.Muted);
        statusBody.Controls.Add(sendStatus);
        Column.Controls.Add(statusCard);

        var (start, startBody) = NewCard("기기를 연결해 보세요");
        startCard = start;
        startBody.Controls.Add(Caption("폰·태블릿에 ClipBridge 앱을 설치한 뒤, ‘기기 추가’를 눌러 나온 4자리 코드를 앱에 입력하면 연결됩니다. 연결되면 어느 기기에서 복사하든 다른 기기로 바로 갑니다.", Theme.Body, Theme.Muted));
        var add = new FlatButton("기기 추가", primary: true);
        add.Click += (_, _) => shell.ShowAddDevice();
        var join = new FlatButton("다른 기기의 코드 입력");
        join.Click += (_, _) => shell.ShowJoin();
        var app = new FlatButton("Android 앱 받기");
        app.Click += (_, _) => MainForm.OpenUrl(Updater.ReleasesPage);
        startBody.Controls.Add(Row(add, join, app));
        Column.Controls.Add(startCard);

        var (filesCard, filesBody) = NewCard("파일 보내기");
        filesBody.Controls.Add(Caption("PDF 같은 파일을 연결된 모든 기기로 보냅니다(한 개당 최대 14 MB). 창에 끌어다 놓거나, 탐색기에서 파일을 오른쪽 클릭해 ‘보내기 → ClipBridge’를 골라도 됩니다. 받은 파일은 다운로드\\ClipBridge 폴더에 저장됩니다.", Theme.Body, Theme.Muted));
        var pick = new FlatButton("파일 선택", primary: true);
        pick.Click += (_, _) => shell.ChooseFilesToSend();
        var folder = new FlatButton("받은 파일 폴더 열기");
        folder.Click += (_, _) => FileTransfer.OpenFolder();
        filesBody.Controls.Add(Row(pick, folder));
        Column.Controls.Add(filesCard);

        var (latestCard, latestBody) = NewCard("최근 항목");
        latestMeta = Caption("", Theme.Small, Theme.Muted);
        latestText = Caption("아직 주고받은 항목이 없습니다.", Theme.Body, Theme.Muted);
        latestBody.Controls.Add(latestMeta);
        latestBody.Controls.Add(preview);
        latestBody.Controls.Add(latestText);
        copyLatest.Click += async (_, _) => { if (latest != null) await shell.CopyItem(latest); };
        var all = new FlatButton("기록 전체 보기");
        all.Click += (_, _) => shell.Navigate("history");
        latestBody.Controls.Add(Row(copyLatest, all));
        Column.Controls.Add(latestCard);

        Watch(h => shell.Sync.StatusChanged += h, h => shell.Sync.StatusChanged -= h, () => shell.OnUi(RefreshStatus));
        Watch(h => shell.Sync.State.Changed += h, h => shell.Sync.State.Changed -= h, () => shell.OnUi(RefreshStatus));
        Watch(h => shell.LatestChanged += h, h => shell.LatestChanged -= h, () => shell.OnUi(ShowLatest));
        Watch(h => shell.SendStatusChanged += h, h => shell.SendStatusChanged -= h, () => shell.OnUi(() => sendStatus.Text = shell.SendStatus));
        sendStatus.Text = shell.SendStatus;
        refresh.Tick += (_, _) => RefreshStatus(); // Online/offline changes with time as well.
        refresh.Start();
        Disposed += (_, _) => { refresh.Dispose(); tips.Dispose(); };
        RefreshStatus();
        ShowLatest();
    }

    public void RefreshStatus()
    {
        if (IsDisposed) return;
        var sync = shell.Sync;
        dot.ForeColor = sync.Status switch { SyncState.Online => Theme.Online, SyncState.Connecting => Theme.Warning, _ => Theme.Danger };
        status.Text = sync.Status switch { SyncState.Online => "연결됨", SyncState.Connecting => "연결 중…", _ => "오프라인" };
        var members = sync.State.Members.OrderBy(m => m.Value.Name, StringComparer.CurrentCulture).ToList();
        string detail = sync.Status == SyncState.Offline ? sync.StatusText + "\n" : "";
        summary.Text = detail + $"연결된 기기 {members.Count}대";
        deviceTiles.SuspendLayout();
        foreach (Control c in deviceTiles.Controls.Cast<Control>().ToList()) c.Dispose();
        deviceTiles.Controls.Clear();
        foreach (var (_, m) in members)
            deviceTiles.Controls.Add(new DeviceTile(m.Name, m.Platform == "windows", sync.IsOnline(m), "마지막 활동 " + Theme.Ago(m.LastSeen)));
        deviceTiles.Visible = members.Count > 0;
        deviceTiles.ResumeLayout();
        startCard.Visible = members.Count == 0;
    }

    void ShowLatest()
    {
        if (IsDisposed) return;
        latest = shell.Latest;
        var old = preview.Image;
        preview.Image = null;
        old?.Dispose();
        if (latest == null) { copyLatest.Visible = false; preview.Visible = false; return; }
        latestMeta.Text = $"{latest.Origin} · {Theme.Ago(latest.Time)}";
        copyLatest.Visible = true;
        if (latest.Kind == HistoryKind.Image)
        {
            preview.Image = Thumbnails.Load(shell.History.ImagePath(latest), 720);
            preview.Visible = preview.Image != null;
            latestText.Text = "";
            latestText.Visible = false;
        }
        else
        {
            preview.Visible = false;
            latestText.Visible = true;
            string t = latest.Text ?? "";
            latestText.Text = t.Length > 400 ? t[..400] + "…" : t;
            latestText.ForeColor = Theme.Text;
        }
    }
}

static class Thumbnails
{
    /// <summary>Loads a scaled copy without keeping the file locked.</summary>
    public static Image? Load(string path, int max)
    {
        try
        {
            using var stream = new MemoryStream(File.ReadAllBytes(path));
            using var full = Image.FromStream(stream);
            double scale = Math.Min(1.0, (double)max / Math.Max(full.Width, full.Height));
            var thumb = new Bitmap(Math.Max(1, (int)(full.Width * scale)), Math.Max(1, (int)(full.Height * scale)));
            using var g = Graphics.FromImage(thumb);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(full, 0, 0, thumb.Width, thumb.Height);
            return thumb;
        }
        catch { return null; }
    }
}
