namespace ClipBridge;

class HomePage : Page
{
    readonly MainForm shell;
    readonly Label dot = new() { Text = "●", AutoSize = true, Font = new Font(Theme.FontName, 14f), Margin = new Padding(0, 0, 4, 0) };
    readonly Label status = new() { AutoSize = true, Font = Theme.Subtitle, ForeColor = Theme.Text, Margin = new Padding(0, 3, 0, 0) };
    readonly Label summary;
    readonly Label sendStatus;
    readonly Card startCard;
    readonly PictureBox preview = new() { SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(360, 200), Visible = false, Margin = new Padding(0, 4, 0, 8), BackColor = Theme.Surface };
    readonly Label latestText;
    readonly Label latestMeta;
    readonly FlatButton copyLatest = new("다시 복사") { Visible = false };
    HistoryItem? latest;

    public HomePage(MainForm shell) : base("홈")
    {
        this.shell = shell;
        var (statusCard, statusBody) = NewCard();
        statusBody.Controls.Add(Row(dot, status));
        summary = Caption("", Theme.Body, Theme.Muted);
        statusBody.Controls.Add(summary);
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
        RefreshStatus();
        ShowLatest();
    }

    public void RefreshStatus()
    {
        if (IsDisposed) return;
        var sync = shell.Sync;
        dot.ForeColor = sync.Status switch { SyncState.Online => Theme.Online, SyncState.Connecting => Theme.Warning, _ => Theme.Danger };
        status.Text = sync.Status switch { SyncState.Online => "연결됨", SyncState.Connecting => "연결 중…", _ => "오프라인" };
        int count = sync.State.Members.Count;
        string detail = sync.Status == SyncState.Offline ? sync.StatusText + "\n" : "";
        summary.Text = detail + $"이 기기: {sync.State.Name} · 연결된 기기 {count}대";
        startCard.Visible = count == 0;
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
