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
    readonly FlatButton clearFiles = new("모두 빼기") { Visible = false };
    readonly FlatButton selectAll = new("연결된 기기 전체 선택");
    readonly FlatButton share = new("공유하기", primary: true) { Enabled = false };
    readonly Label shareSummary = Caption("", Theme.Body, Theme.Muted);
    readonly Label noDevices = Caption("연결된 기기가 없습니다. 설정에서 기기를 추가하세요.", Theme.Body, Theme.Muted);
    readonly FlowLayoutPanel staged = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Surface, Margin = Theme.Pad(0, 6, 0, 0) };
    readonly FlowLayoutPanel deviceTiles = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, BackColor = Theme.Surface, Margin = Theme.Pad(0, 2, 0, 0) };
    readonly FlowLayoutPanel list = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Surface, Margin = Theme.Pad(0, 4, 0, 0) };
    readonly System.Windows.Forms.Timer reload = new() { Interval = 400 };
    FileSystemWatcher? watcher;
    bool dirty = true;
    int filledWidth;

    public FilesPage(MainForm shell) : base("파일 공유")
    {
        this.shell = shell;

        string limit = Protocol.MaxFileFor(shell.Sync.State.Group.Server) > Protocol.MaxData ? "500 MB" : "14 MB(개인 중계 서버에서는 500 MB)";
        var (sendCard, sendBody) = NewCard("파일 보내기", $"① 보낼 파일을 고르고(여러 개 가능, 한 개당 최대 {limit}) ② 받을 기기를 눌러 선택한 뒤 ③ ‘공유하기’를 누르세요. 선택하지 않은 기기는 파일을 내려받지 않습니다.\n받는 기기에서는 클립보드가 아니라 다운로드\\ClipBridge 폴더에 저장됩니다.\n창에 끌어다 놓거나, 탐색기에서 오른쪽 클릭 → 보내기 → ClipBridge를 골라도 여기에 담깁니다.");
        var pick = new FlatButton("파일 선택");
        pick.Click += (_, _) => shell.ChooseFilesToSend();
        clearFiles.Click += (_, _) => shell.ClearStaged();
        // In files secret mode the received files card is left out, but the folder stays one click away here.
        folderInSend.Click += (_, _) => FileTransfer.OpenFolder();
        cancel.Click += (_, _) => shell.CancelTransfer();
        cancel.Visible = shell.TransferActive;
        sendBody.Controls.Add(Row(pick, clearFiles, folderInSend, cancel));
        sendBody.Controls.Add(staged);

        // Devices: tiles like the home page's; a click selects or deselects, several can be selected.
        var devicesLabel = Caption("받을 기기", Theme.Bold);
        devicesLabel.Margin = new Padding(0, Math.Max(0, (Theme.ControlHeight - devicesLabel.PreferredHeight) / 2), Theme.Scale(12), 0);
        selectAll.Click += (_, _) =>
        {
            var ids = shell.Sync.State.Members.Select(m => m.Key).ToList();
            bool all = ids.Count > 0 && ids.All(shell.SelectedDevices.Contains);
            if (all) shell.SelectedDevices.Clear(); else shell.SelectedDevices.UnionWith(ids);
            FillDevices();
        };
        var devicesRow = Row(devicesLabel, selectAll);
        devicesRow.Margin = Theme.Pad(0, 14, 0, 0);
        sendBody.Controls.Add(devicesRow);
        sendBody.Controls.Add(noDevices);
        sendBody.Controls.Add(deviceTiles);

        share.Click += (_, _) => shell.ShareStaged();
        shareSummary.Margin = new Padding(Theme.Scale(4), Math.Max(0, (Theme.ControlHeight - shareSummary.PreferredHeight) / 2), 0, 0);
        var shareRow = Row(share, shareSummary);
        shareRow.Margin = Theme.Pad(0, 10, 0, 0);
        sendBody.Controls.Add(shareRow);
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

        Watch(h => shell.StagedChanged += h, h => shell.StagedChanged -= h, () => shell.OnUi(FillStaged));
        Watch(h => shell.Sync.State.Changed += h, h => shell.Sync.State.Changed -= h, () => shell.OnUi(FillDevices));
        Watch(h => shell.Sync.StatusChanged += h, h => shell.Sync.StatusChanged -= h, () => shell.OnUi(FillDevices));
        FillStaged();
        FillDevices();
        Watch(h => shell.TransferChanged += h, h => shell.TransferChanged -= h, () => { if (!IsDisposed) cancel.Visible = shell.TransferActive; });
        Watch(h => shell.SendStatusChanged += h, h => shell.SendStatusChanged -= h, () => shell.OnUi(() => sendStatus.Text = shell.SendStatus));
        reload.Tick += (_, _) => { reload.Stop(); dirty = true; if (Visible) Fill(); };
        StartWatching();
        Column.Resize += (_, _) => { if (Visible && RowWidth() != filledWidth) Fill(); else if (RowWidth() != filledWidth) dirty = true; };
        Column.Resize += (_, _) => { foreach (Control c in staged.Controls) c.Width = RowWidth(); };
        Disposed += (_, _) => { reload.Dispose(); watcher?.Dispose(); };
    }

    /// <summary>The files waiting to be sent, each with a button to take it out again.</summary>
    void FillStaged()
    {
        if (IsDisposed) return;
        staged.SuspendLayout();
        foreach (Control c in staged.Controls.Cast<Control>().ToList()) c.Dispose();
        staged.Controls.Clear();
        foreach (string path in shell.StagedFiles) staged.Controls.Add(new StagedFileRow(shell, path, RowWidth()));
        staged.Visible = shell.StagedFiles.Count > 0;
        staged.ResumeLayout();
        clearFiles.Visible = shell.StagedFiles.Count > 1;
        UpdateShare();
    }

    /// <summary>One tile per device in the group, selected ones highlighted. Selection survives the tiles being rebuilt.</summary>
    void FillDevices()
    {
        if (IsDisposed) return;
        var sync = shell.Sync;
        var members = sync.State.Members.OrderBy(m => m.Value.Name, StringComparer.CurrentCulture).ToList();
        shell.SelectedDevices.IntersectWith(members.Select(m => m.Key));
        // With a single other device there is nothing to choose, so it starts selected.
        if (members.Count == 1 && !singleChosen) { shell.SelectedDevices.Add(members[0].Key); singleChosen = true; }
        if (members.Count != 1) singleChosen = false;
        deviceTiles.SuspendLayout();
        foreach (Control c in deviceTiles.Controls.Cast<Control>().ToList()) c.Dispose();
        deviceTiles.Controls.Clear();
        foreach (var (id, m) in members)
        {
            var tile = new DeviceTile(m.Name, m.Platform == "windows", sync.IsOnline(m), "마지막 활동 " + Theme.Ago(m.LastSeen), id, selectable: true)
            {
                Selected = shell.SelectedDevices.Contains(id),
            };
            tile.SelectedChanged += () =>
            {
                if (tile.Selected) shell.SelectedDevices.Add(tile.DeviceId); else shell.SelectedDevices.Remove(tile.DeviceId);
                UpdateShare();
            };
            deviceTiles.Controls.Add(tile);
        }
        deviceTiles.Visible = members.Count > 0;
        deviceTiles.ResumeLayout();
        noDevices.Visible = members.Count == 0;
        selectAll.Visible = members.Count > 1;
        UpdateShare();
    }

    bool singleChosen;

    /// <summary>Enables 공유하기 once there are files and devices, and says what it will do.</summary>
    void UpdateShare()
    {
        if (IsDisposed) return;
        var ids = shell.Sync.State.Members.Select(m => m.Key).ToList();
        int devices = ids.Count(shell.SelectedDevices.Contains);
        int files = shell.StagedFiles.Count;
        selectAll.Text = ids.Count > 0 && devices == ids.Count ? "전체 선택 해제" : "연결된 기기 전체 선택";
        share.Enabled = files > 0 && devices > 0;
        shareSummary.Text = files == 0 ? "먼저 보낼 파일을 고르세요."
            : devices == 0 ? $"파일 {files}개 · 받을 기기를 눌러 선택하세요."
            : $"파일 {files}개를 기기 {devices}대로 보냅니다.";
        shareSummary.ForeColor = share.Enabled ? Theme.Text : Theme.Muted;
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

    int RowWidth() => Math.Max(Theme.Scale(320), Column.ClientSize.Width - Column.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - Theme.Scale(48));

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
        Margin = Theme.Pad(0, 0, 0, 2);
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleName = file.Name;
        var menu = new ContextMenuStrip();
        menu.Items.Add("열기", null, (_, _) => Open());
        menu.Items.Add("폴더에서 보기", null, (_, _) => FileTransfer.Reveal(file.FullName));
        menu.Items.Add("다른 기기로 다시 보내기…", null, (_, _) => shell.StageFiles(new[] { file.FullName }));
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

/// <summary>A file waiting to be sent: icon, name and size, with ✕ on the right to take it out of the list.</summary>
class StagedFileRow : Control
{
    readonly MainForm shell;
    readonly string path;
    readonly string meta;
    bool hover, overRemove;

    public StagedFileRow(MainForm shell, string path, int width)
    {
        this.shell = shell;
        this.path = path;
        long size = 0;
        try { size = new FileInfo(path).Length; } catch { }
        meta = FileTransfer.Megabytes(size);
        Text = Path.GetFileName(path);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(width, Math.Max(Theme.Scale(38), Theme.Body.Height + Theme.Scale(16)));
        Margin = Theme.Pad(0, 0, 0, 2);
        AccessibleName = Text;
        AccessibleRole = AccessibleRole.ListItem;
    }

    Rectangle RemoveBox => new(Width - Height, 0, Height, Height);

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = overRemove = false; Cursor = Cursors.Default; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool over = RemoveBox.Contains(e.Location);
        if (over != overRemove) { overRemove = over; Cursor = over ? Cursors.Hand : Cursors.Default; Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left && RemoveBox.Contains(e.Location)) BeginInvoke(() => shell.UnstageFile(path));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.SolidBackColor(Parent));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), Theme.Scale(8)))
        {
            using var fill = new SolidBrush(hover ? Theme.Hover : Theme.Background);
            g.FillPath(fill, path);
        }
        int pad = Theme.Scale(10), icon = Theme.Scale(24);
        TextRenderer.DrawText(g, Theme.IconFile, Theme.Icons, new Rectangle(pad, 0, icon, Height), Theme.Accent, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        int metaWidth = TextRenderer.MeasureText(meta, Theme.Small).Width;
        var remove = RemoveBox;
        int x = pad + icon + Theme.Scale(8);
        int metaX = remove.Left - metaWidth - Theme.Scale(4);
        TextRenderer.DrawText(g, Text, Theme.Body, new Rectangle(x, 0, Math.Max(0, metaX - x - Theme.Scale(8)), Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        TextRenderer.DrawText(g, meta, Theme.Small, new Rectangle(metaX, 0, metaWidth, Height), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine);
        if (overRemove)
        {
            using var circle = new SolidBrush(Theme.Blend(Theme.Hover, Theme.Text, 0.12));
            int d = Theme.Scale(26);
            g.FillEllipse(circle, remove.X + (remove.Width - d) / 2, remove.Y + (remove.Height - d) / 2, d, d);
        }
        using var small = new Font(Theme.Icons.FontFamily, 9f);
        TextRenderer.DrawText(g, Theme.IconClose, small, remove, overRemove ? Theme.Danger : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
    }
}
