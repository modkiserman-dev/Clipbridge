namespace ClipBridge;

class HistoryPage : Page
{
    readonly MainForm shell;
    readonly FlatButton imagesTab = new("이미지");
    readonly FlatButton textsTab = new("텍스트");
    readonly InputBox search = new(Theme.Scale(260)) { Placeholder = "텍스트 검색", Margin = Theme.Pad(16, 0, 8, 0) };
    readonly FlowLayoutPanel grid = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, BackColor = Theme.Background, Margin = Theme.Pad(0, 8, 0, 0) };
    readonly Label empty;
    readonly Label hint;
    HistoryKind kind = HistoryKind.Image;
    bool dirty = true;

    public HistoryPage(MainForm shell) : base("클립보드 기록")
    {
        this.shell = shell;
        hint = Caption("", Theme.Body, Theme.Muted);
        Column.Controls.Add(hint);
        var clear = FlatButton.Danger("고정 안 한 항목 모두 지우기");
        clear.Click += (_, _) =>
        {
            if (MessageBox.Show(FindForm(), (kind == HistoryKind.Image ? "이미지" : "텍스트") + " 기록을 지울까요? 고정한 항목은 남습니다.", "기록 지우기", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
                shell.History.Clear(kind);
        };
        imagesTab.Click += (_, _) => ShowKind(HistoryKind.Image);
        textsTab.Click += (_, _) => ShowKind(HistoryKind.Text);
        search.TextChanged += (_, _) => Fill();
        var bar = Row(imagesTab, textsTab, search, clear);
        bar.Tag = "natural";
        Column.Controls.Add(bar);
        empty = Caption("", Theme.Body, Theme.Muted);
        Column.Controls.Add(empty);
        Column.Controls.Add(grid);
        Watch(h => shell.History.Changed += h, h => shell.History.Changed -= h, () => shell.OnUi(() => { if (IsDisposed) return; dirty = true; if (Visible) Fill(); }));
        ShowKind(HistoryKind.Image);
    }

    public override void OnShown() { if (dirty) Fill(); }

    void ShowKind(HistoryKind k)
    {
        kind = k;
        foreach (var (button, active) in new[] { (imagesTab, k == HistoryKind.Image), (textsTab, k == HistoryKind.Text) })
        {
            button.BackColor = active ? Theme.AccentSoft : Theme.Surface;
            button.ForeColor = active ? Theme.Accent : Theme.Text;
            button.Font = active ? Theme.Bold : Theme.Body;
        }
        search.Visible = k == HistoryKind.Text;
        Fill();
    }

    void Fill()
    {
        dirty = false;
        hint.Text = $"최근 텍스트 {shell.Settings.HistoryTexts}개, 이미지 {shell.Settings.HistoryImages}개까지 보관합니다(설정에서 변경). 누르면 바로 복사되고, 휴지통을 누르면 삭제, 핀을 누르면 고정됩니다. 고정한 항목은 지워지지 않습니다. 오른쪽 클릭으로 저장·삭제할 수 있습니다.";
        grid.SuspendLayout();
        foreach (Control c in grid.Controls.Cast<Control>().ToList()) c.Dispose();
        grid.Controls.Clear();
        var items = shell.History.Items(kind);
        if (kind == HistoryKind.Text && search.Text.Trim().Length > 0)
            items = items.Where(i => (i.Text ?? "").Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList();
        empty.Text = items.Count == 0 ? (kind == HistoryKind.Image ? "보관된 이미지가 없습니다." : "보관된 텍스트가 없습니다.") : $"{items.Count}개";
        foreach (var item in items) grid.Controls.Add(kind == HistoryKind.Image ? new ImageTile(shell, item) : new TextTile(shell, item, Column.ClientSize.Width - Theme.Scale(80)));
        grid.ResumeLayout();
    }

    public static ContextMenuStrip Menu(MainForm shell, HistoryItem item)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("복사", null, async (_, _) => await shell.CopyItem(item));
        menu.Items.Add("다른 기기로 보내기", null, async (_, _) => await shell.ResendItem(item));
        menu.Items.Add(item.Pinned ? "고정 해제" : "고정", null, (_, _) => shell.History.TogglePin(item.Id));
        if (item.Kind == HistoryKind.Image)
            menu.Items.Add("파일로 저장…", null, (_, _) =>
            {
                string ext = History.ImageMime(item) == "image/jpeg" ? "jpg" : "png";
                using var dialog = new SaveFileDialog { Filter = $"{ext.ToUpperInvariant()} 이미지|*.{ext}", FileName = $"ClipBridge-{DateTimeOffset.FromUnixTimeMilliseconds(item.Time).ToLocalTime():yyyyMMdd-HHmmss}.{ext}" };
                if (dialog.ShowDialog() == DialogResult.OK) File.Copy(shell.History.ImagePath(item), dialog.FileName, true);
            });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("삭제", null, (_, _) => shell.History.Remove(item.Id));
        return menu;
    }
}

/// <summary>Delete and pin buttons drawn in the bottom-right corner of a history tile (delete on the left).</summary>
static class TileGlyphs
{
    const string PinOutline = "\uE718", PinFilled = "\uE840";
    public enum Spot { None, Delete, Pin }

    public static Rectangle Pin(Control tile) => new(tile.Width - Theme.Scale(36), tile.Height - Theme.Scale(36), Theme.Scale(30), Theme.Scale(30));
    public static Rectangle Delete(Control tile) => new(tile.Width - Theme.Scale(68), tile.Height - Theme.Scale(36), Theme.Scale(30), Theme.Scale(30));

    public static Spot At(Control tile, Point p) => Pin(tile).Contains(p) ? Spot.Pin : Delete(tile).Contains(p) ? Spot.Delete : Spot.None;

    public static void Draw(Graphics g, Control tile, bool pinned, Spot hover)
    {
        foreach (var (spot, r) in new[] { (Spot.Delete, Delete(tile)), (Spot.Pin, Pin(tile)) })
        {
            if (hover == spot)
            {
                using var path = Theme.Round(r, Theme.Scale(6));
                using var fill = new SolidBrush(Theme.Hover);
                g.FillPath(fill, path);
            }
            if (spot == Spot.Pin)
                TextRenderer.DrawText(g, pinned ? PinFilled : PinOutline, Theme.Icons, r, pinned ? Theme.Accent : Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            else
                TextRenderer.DrawText(g, Theme.IconDelete, Theme.Icons, r, hover == spot ? Theme.Danger : Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>Handles a left click on a tile: delete, pin, or (elsewhere) copy.</summary>
    public static async Task Click(MainForm shell, HistoryItem item, Control tile, Point p)
    {
        switch (At(tile, p))
        {
            case Spot.Pin: shell.History.TogglePin(item.Id); break;
            case Spot.Delete: shell.History.Remove(item.Id); break;
            default: await shell.CopyItem(item); break;
        }
    }
}

class ImageTile : Control
{
    readonly MainForm shell;
    readonly HistoryItem item;
    readonly Image? thumb;
    bool hover;

    public ImageTile(MainForm shell, HistoryItem item)
    {
        this.shell = shell;
        this.item = item;
        Size = Theme.Dim(200, 172);
        Margin = Theme.Pad(0, 0, 12, 12);
        Cursor = Cursors.Hand;
        DoubleBuffered = true;
        thumb = Thumbnails.Load(shell.History.ImagePath(item), Theme.Scale(360));
        ContextMenuStrip = HistoryPage.Menu(shell, item);
        AccessibleName = $"이미지, {item.Origin}, {Theme.Ago(item.Time)}";
        var tip = new ThemedToolTip();
        tip.SetToolTip(this, "클릭해서 복사 · 휴지통으로 삭제 · 핀으로 고정");
        Disposed += (_, _) => tip.Dispose();
    }

    TileGlyphs.Spot spot;
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; spot = TileGlyphs.Spot.None; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        var over = TileGlyphs.At(this, e.Location);
        if (over != spot) { spot = over; Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override async void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left) await TileGlyphs.Click(shell, item, this, e.Location);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Background);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = Theme.Round(r, Theme.Scale(10)))
        using (var fill = new SolidBrush(Theme.Surface))
        using (var pen = new Pen(hover ? Theme.Accent : Theme.Border, hover ? 2 : 1))
        {
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }
        var area = new Rectangle(Theme.Scale(8), Theme.Scale(8), Width - Theme.Scale(16), Height - Theme.Scale(48));
        if (thumb != null)
        {
            double scale = Math.Min((double)area.Width / thumb.Width, (double)area.Height / thumb.Height);
            int w = (int)(thumb.Width * scale), h = (int)(thumb.Height * scale);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(thumb, area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
        }
        TextRenderer.DrawText(g, item.Origin, Theme.Small, new Rectangle(Theme.Scale(10), Height - Theme.Scale(38), Width - Theme.Scale(82), Theme.Scale(18)), Theme.Text, TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, Theme.Ago(item.Time), Theme.Small, new Rectangle(Theme.Scale(10), Height - Theme.Scale(20), Width - Theme.Scale(82), Theme.Scale(16)), Theme.Muted, TextFormatFlags.EndEllipsis);
        TileGlyphs.Draw(g, this, item.Pinned, spot);
    }

    protected override void Dispose(bool disposing) { if (disposing) { thumb?.Dispose(); ContextMenuStrip?.Dispose(); } base.Dispose(disposing); }
}

class TextTile : Control
{
    readonly MainForm shell;
    readonly HistoryItem item;
    readonly string preview;
    bool hover;

    public TextTile(MainForm shell, HistoryItem item, int width)
    {
        this.shell = shell;
        this.item = item;
        string t = (item.Text ?? "").Replace("\r", "");
        preview = t.Length > 300 ? t[..300] + "…" : t;
        Size = new Size(Math.Max(Theme.Scale(320), width), Theme.Scale(74));
        Margin = Theme.Pad(0, 0, 0, 8);
        Cursor = Cursors.Hand;
        DoubleBuffered = true;
        ContextMenuStrip = HistoryPage.Menu(shell, item);
        AccessibleName = "텍스트: " + preview;
    }

    TileGlyphs.Spot spot;
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; spot = TileGlyphs.Spot.None; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        var over = TileGlyphs.At(this, e.Location);
        if (over != spot) { spot = over; Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override async void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left) await TileGlyphs.Click(shell, item, this, e.Location);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Background);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = Theme.Round(r, Theme.Scale(10)))
        using (var fill = new SolidBrush(Theme.Surface))
        using (var pen = new Pen(hover ? Theme.Accent : Theme.Border, hover ? 2 : 1))
        {
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }
        TextRenderer.DrawText(g, preview, Theme.Body, new Rectangle(Theme.Scale(14), Theme.Scale(8), Width - Theme.Scale(60), Theme.Scale(40)), Theme.Text, TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, $"{item.Origin} · {Theme.Ago(item.Time)}", Theme.Small, new Rectangle(Theme.Scale(14), Height - Theme.Scale(24), Width - Theme.Scale(92), Theme.Scale(18)), Theme.Muted, TextFormatFlags.EndEllipsis);
        TileGlyphs.Draw(g, this, item.Pinned, spot);
    }

    protected override void Dispose(bool disposing) { if (disposing) ContextMenuStrip?.Dispose(); base.Dispose(disposing); }
}
