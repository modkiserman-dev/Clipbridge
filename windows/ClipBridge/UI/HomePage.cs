namespace ClipBridge;

class HomePage : Page
{
    readonly MainForm shell;
    readonly Label dot = new() { Text = "●", AutoSize = true, Font = new Font(Theme.FontName, 14f), Margin = new Padding(0, 0, 4, 0) };
    readonly Label status = new() { AutoSize = true, Font = Theme.Subtitle, ForeColor = Theme.Text, Margin = new Padding(0, 3, 0, 0) };
    readonly Label summary;
    readonly Card startCard;
    readonly CheckBox autoSend = new() { Text = "PC에서 복사할 때마다 자동으로 보내기", AutoSize = true, Font = Theme.Body, Margin = new Padding(0, 10, 0, 0) };
    readonly Label sendResult;
    readonly PictureBox preview = new() { SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(360, 200), Visible = false, Margin = new Padding(0, 4, 0, 8), BackColor = Theme.Background };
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
        Column.Controls.Add(statusCard);

        var (start, startBody) = NewCard("기기를 연결해 보세요");
        startCard = start;
        startBody.Controls.Add(Caption("폰·태블릿에 ClipBridge 앱을 설치한 뒤, 이 PC에서 ‘기기 추가’를 누르고 앱에 4자리 코드를 입력하면 연결됩니다.", Theme.Body, Theme.Muted));
        var add = new FlatButton("기기 추가", primary: true);
        add.Click += (_, _) => shell.ShowAddDevice();
        var app = new FlatButton("Android 앱 받기");
        app.Click += (_, _) => shell.Navigate("devices");
        startBody.Controls.Add(Row(add, app));
        Column.Controls.Add(startCard);

        var (sendCard, sendBody) = NewCard("보내기");
        sendBody.Controls.Add(Caption("PC 클립보드의 텍스트나 이미지를 연결된 모든 기기로 보냅니다. 폰에서는 스크린샷 → 공유 → ClipBridge를 누르면 이 PC로 옵니다.", Theme.Body, Theme.Muted));
        var send = new FlatButton("현재 클립보드 보내기", primary: true);
        send.Click += async (_, _) => await shell.SendClipboard();
        sendBody.Controls.Add(Row(send));
        autoSend.Checked = shell.Settings.AutoSendPcClipboard;
        autoSend.CheckedChanged += (_, _) => { shell.Settings.AutoSendPcClipboard = autoSend.Checked; shell.Settings.Save(); };
        sendBody.Controls.Add(autoSend);
        sendResult = Caption("", Theme.Small, Theme.Muted);
        sendBody.Controls.Add(sendResult);
        Column.Controls.Add(sendCard);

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

        shell.Sync.StatusChanged += () => shell.OnUi(RefreshStatus);
        shell.Sync.State.Changed += () => shell.OnUi(RefreshStatus);
        shell.LatestChanged += () => shell.OnUi(ShowLatest);
        RefreshStatus();
        ShowLatest();
    }

    public void SetSendResult(string text) => sendResult.Text = text;
    public void SetAutoSend(bool value) => autoSend.Checked = value;

    public void RefreshStatus()
    {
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
