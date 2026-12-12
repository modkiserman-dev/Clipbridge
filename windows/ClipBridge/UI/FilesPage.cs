using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace ClipBridge;

/// <summary>Sending files (several at once) and the list of files received into Downloads\ClipBridge.</summary>
class FilesPage : Page
{
    readonly MainForm shell;
    readonly Label sendStatus;
    readonly Label empty;
    readonly Card receivedCard;
    readonly FlatButton folderInSend = new("받은 파일 폴더 열기") { Visible = false };
    readonly FlatButton cancel = FlatButton.Danger("전송 취소");
    readonly FlowLayoutPanel list = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Surface, Margin = new Padding(0, 4, 0, 0) };
    readonly System.Windows.Forms.Timer reload = new() { Interval = 400 };
    FileSystemWatcher? watcher;
    bool dirty = true;
    int filledWidth;

    public FilesPage(MainForm shell) : base("파일 공유")
    {
        this.shell = shell;

        string limit = Protocol.MaxFileFor(shell.Sync.State.Group.Server) > Protocol.MaxData ? "500 MB" : "14 MB(개인 중계 서버에서는 500 MB)";
        var (sendCard, sendBody) = NewCard("파일 보내기", $"여러 개를 한 번에 골라 연결된 모든 기기로 보냅니다. 한 개당 최대 {limit}입니다.\n사진을 여러 장 보낼 때도 여기를 쓰세요. 받는 기기에서는 클립보드가 아니라 다운로드\\ClipBridge 폴더에 저장됩니다.\n창에 끌어다 놓거나, 탐색기에서 오른쪽 클릭 → 보내기 → ClipBridge를 골라도 됩니다.");
        var pick = new FlatButton("파일 선택", primary: true);
        pick.Click += (_, _) => shell.ChooseFilesToSend();
        // In files secret mode the received files card is left out, but the folder stays one click away here.
        folderInSend.Click += (_, _) => FileTransfer.OpenFolder();
        cancel.Click += (_, _) => shell.CancelTransfer();
        cancel.Visible = shell.TransferActive;
        sendBody.Controls.Add(Row(pick, folderInSend, cancel));
        sendStatus = Caption(shell.SendStatus, Theme.Small, Theme.Muted);
        sendBody.Controls.Add(sendStatus);
        Column.Controls.Add(sendCard);

        (receivedCard, var receivedBody) = NewCard("받은 파일", "다른 기기에서 받은 파일입니다. 다운로드\\ClipBridge 폴더에 저장되어 있습니다.\n누르면 열리고, 오른쪽 클릭으로 폴더에서 보거나 다른 기기로 다시 보낼 수 있습니다.");
        var folder = new FlatButton("받은 파일 폴더 열기");
        folder.Click += (_, _) => FileTransfer.OpenFolder();
        receivedBody.Controls.Add(Row(folder));
        empty = Caption("", Theme.Body, Theme.Muted);
        receivedBody.Controls.Add(empty);
        receivedBody.Controls.Add(list);
        Column.Controls.Add(receivedCard);

        Watch(h => shell.TransferChanged += h, h => shell.TransferChanged -= h, () => { if (!IsDisposed) cancel.Visible = shell.TransferActive; });
        Watch(h => shell.SendStatusChanged += h, h => shell.SendStatusChanged -= h, () => shell.OnUi(() => sendStatus.Text = shell.SendStatus));
        reload.Tick += (_, _) => { reload.Stop(); dirty = true; if (Visible) Fill(); };
        StartWatching();
        Column.Resize += (_, _) => { if (Visible && RowWidth() != filledWidth) Fill(); else if (RowWidth() != filledWidth) dirty = true; };
        Disposed += (_, _) => { reload.Dispose(); watcher?.Dispose(); };
    }

    string watchedFolder = "";
    bool hidden;

    public override void OnShown()
    {
        // The folder or the files secret mode may have changed in the settings.
        if (watchedFolder != FileTransfer.Folder) { watcher?.Dispose(); watcher = null; StartWatching(); dirty = true; }
        if (hidden != shell.Settings.HideFiles) dirty = true;
        if (dirty) Fill();
    }

    /// <summary>Reloads the list shortly after files appear, disappear or are renamed in the folder.</summary>
    void StartWatching()
    {
        try
        {
            watchedFolder = FileTransfer.Folder;
            Directory.CreateDirectory(FileTransfer.Folder);
            watcher = new FileSystemWatcher(FileTransfer.Folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            FileSystemEventHandler changed = (_, _) => shell.OnUi(() => { if (!IsDisposed) { reload.Stop(); reload.Start(); } });
            watcher.Created += changed;
            watcher.Deleted += changed;
            watcher.Changed += changed;
            watcher.Renamed += (s, e) => changed(s, e);
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) { AppPaths.WriteLog("받은 파일 폴더 감시 실패: " + e.Message); }
    }

    int RowWidth() => Math.Max(320, Column.ClientSize.Width - Column.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 48);

    void Fill()
    {
        dirty = false;
        filledWidth = RowWidth();
        // Files secret mode: the whole received files card is left out, names included.
        hidden = shell.Settings.HideFiles;
        receivedCard.Visible = !hidden;
        folderInSend.Visible = hidden;
        if (hidden)
        {
            foreach (Control c in list.Controls.Cast<Control>().ToList()) c.Dispose();
            list.Controls.Clear();
            return;
        }
        List<FileInfo> files;
        try
        {
            var dir = new DirectoryInfo(FileTransfer.Folder);
            files = dir.Exists ? dir.EnumerateFiles().Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0).OrderByDescending(f => f.LastWriteTimeUtc).Take(200).ToList() : new();
        }
        catch { files = new(); }
        list.SuspendLayout();
        foreach (Control c in list.Controls.Cast<Control>().ToList()) c.Dispose();
        list.Controls.Clear();
        foreach (var f in files) list.Controls.Add(new FileRow(shell, f, filledWidth));
        list.ResumeLayout();
        empty.Text = files.Count == 0 ? "아직 받은 파일이 없습니다." : $"{files.Count}개";
    }
}

/// <summary>One received file: icon, name, size and age. Click opens it; right-click offers more.</summary>
class FileRow : Control
{
    readonly FileInfo file;
    readonly string meta;
    Image? thumb;
    bool hover;

    public FileRow(MainForm shell, FileInfo file, int width)
    {
        this.file = file;
        // A preview like File Explorer's (photo, first PDF page, video frame, program icon); the plain icon shows until it is ready.
        int size = Theme.Scale(44);
        string key = ShellThumbnails.Key(file, size);
        thumb = ShellThumbnails.Cached(key);
        if (thumb == null)
            ShellThumbnails.Request(file.FullName, size, image =>
            {
                if (image == null) return;
                shell.OnUi(() => { ShellThumbnails.Remember(key, image); if (!IsDisposed) { thumb = image; Invalidate(); } });
            });
        meta = $"{FormatSize(file.Length)} · {Theme.Ago(new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds())}";
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(width, Theme.Scale(60));
        Margin = new Padding(0, 0, 0, 2);
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleName = file.Name;
        var menu = new ContextMenuStrip();
        menu.Items.Add("열기", null, (_, _) => Open());
        menu.Items.Add("폴더에서 보기", null, (_, _) => FileTransfer.Reveal(file.FullName));
        menu.Items.Add("다른 기기로 다시 보내기", null, (_, _) => shell.SendFiles(new[] { file.FullName }));
        ContextMenuStrip = menu;
        Disposed += (_, _) => menu.Dispose();
    }

    static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes >> 10} KB",
        _ => $"{bytes} B",
    };

    void Open()
    {
        try { Process.Start(new ProcessStartInfo(file.FullName) { UseShellExecute = true }); }
        catch (Exception e) { MessageBox.Show(FindForm(), e.Message, "파일을 열지 못했습니다", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Open(); base.OnMouseClick(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.SolidBackColor(Parent));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (hover)
        {
            using var path = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), Theme.Scale(8));
            using var fill = new SolidBrush(Theme.Hover);
            g.FillPath(fill, path);
        }
        string ext = file.Extension.ToLowerInvariant();
        string icon = ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".heic" or ".bmp" ? Theme.IconImage : Theme.IconFile;
        int pad = Theme.Scale(10), iconBox = Theme.Scale(44);
        var box = new Rectangle(pad, (Height - iconBox) / 2, iconBox, iconBox);
        if (thumb != null)
        {
            double scale = Math.Min((double)box.Width / thumb.Width, (double)box.Height / thumb.Height);
            int w0 = Math.Max(1, (int)(thumb.Width * scale)), h0 = Math.Max(1, (int)(thumb.Height * scale));
            var at = new Rectangle(box.X + (box.Width - w0) / 2, box.Y + (box.Height - h0) / 2, w0, h0);
            using var clip = Theme.Round(at, Theme.Scale(4));
            var state = g.Save();
            g.SetClip(clip);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(thumb, at);
            g.Restore(state);
        }
        else TextRenderer.DrawText(g, icon, Theme.BigIcons, box, Theme.Accent, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        int x = pad + iconBox + Theme.Scale(10), w = Width - x - pad, half = Height / 2;
        TextRenderer.DrawText(g, file.Name, Theme.Body, new Rectangle(x, 0, w, half + Theme.Scale(2)), Theme.Text, TextFormatFlags.Bottom | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        TextRenderer.DrawText(g, meta, Theme.Small, new Rectangle(x, half + Theme.Scale(2), w, half - Theme.Scale(2)), Theme.Muted, TextFormatFlags.Top | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }
}
