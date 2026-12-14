namespace ClipBridge;

/// <summary>Base for sidebar pages: a title and a vertically scrolling column whose cards stretch to the page width.</summary>
class Page : UserControl
{
    protected readonly FlowLayoutPanel Column;
    readonly Label title;

    public Page(string titleText)
    {
        Dock = DockStyle.Fill;
        BackColor = Theme.Background;
        Font = Theme.Body;
        Column = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = Theme.Pad(28, 8, 28, 28),
            BackColor = Theme.Background,
        };
        title = new Label { Text = titleText, Font = Theme.Title, ForeColor = Theme.Text, Dock = DockStyle.Top, Height = Theme.Scale(64), Padding = Theme.Pad(26, 20, 0, 0), BackColor = Theme.Background };
        Controls.Add(Column);
        Controls.Add(title);
        Column.Resize += (_, _) => Stretch();
        Column.ControlAdded += (_, _) => Stretch();
    }

    protected void Stretch()
    {
        int width = Math.Max(Theme.Scale(300), Column.ClientSize.Width - Column.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth);
        Column.SuspendLayout();
        foreach (Control c in Column.Controls)
        {
            if (c.Tag as string == "natural") continue;
            if (c.AutoSize) { c.MinimumSize = new Size(width, 0); c.MaximumSize = new Size(width, 0); }
            else c.Width = width;
        }
        Column.ResumeLayout();
    }

    protected static Label Caption(string text, Font? font = null, Color? color = null) => new()
    {
        Text = text, AutoSize = true, Font = font ?? Theme.Body, ForeColor = color ?? Theme.Text, Margin = Theme.Pad(0, 2, 0, 6), MaximumSize = Theme.Dim(900, 0),
    };

    protected static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = Theme.Pad(0, 6, 0, 0), BackColor = Color.Transparent };
        row.Controls.AddRange(controls);
        return row;
    }

    /// <summary>A card whose content flows top-to-bottom and grows with it.</summary>
    protected static (Card Card, FlowLayoutPanel Body) NewCard(string? heading = null)
    {
        var card = new Card { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Theme.Pad(0, 0, 0, 14) };
        var body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Surface, Margin = Padding.Empty };
        card.Controls.Add(body);
        if (heading != null) body.Controls.Add(Caption(heading, Theme.Subtitle));
        return (card, body);
    }

    /// <summary>
    /// A card whose heading has an ⓘ button: the longer explanation shows when the pointer rests on it or it is clicked,
    /// instead of taking up room on the page (as on Android). It is drawn inside the window (<see cref="InfoPopup"/>).
    /// </summary>
    protected static (Card Card, FlowLayoutPanel Body) NewCard(string heading, string info)
    {
        var (card, body) = NewCard();
        var title = Caption(heading, Theme.Subtitle);
        title.Margin = Theme.Pad(0, 2, 2, 6);
        var glyph = new Label
        {
            Text = "\uE946", // Segoe MDL2 / Fluent "Info".
            Font = Theme.Icons, ForeColor = Theme.Muted, AutoSize = true, Cursor = Cursors.Hand,
            Margin = new Padding(0, Theme.Scale(5), 0, 0), AccessibleName = "설명 보기", AccessibleRole = AccessibleRole.PushButton,
        };
        // The explanation shows while the pointer rests on the ⓘ; a click keeps it open until the next click anywhere.
        glyph.MouseEnter += (_, _) => { glyph.ForeColor = Theme.Text; if (!InfoPopup.IsOpenFor(glyph)) InfoPopup.Open(glyph, info, pinned: false); };
        glyph.MouseLeave += (_, _) => { glyph.ForeColor = Theme.Muted; if (InfoPopup.IsOpenFor(glyph) && !InfoPopup.IsPinnedFor(glyph)) InfoPopup.CloseAll(); };
        glyph.Click += (_, _) =>
        {
            if (InfoPopup.IsPinnedFor(glyph)) InfoPopup.CloseAll();
            else InfoPopup.Open(glyph, info, pinned: true);
        };
        glyph.Disposed += (_, _) => { if (InfoPopup.IsOpenFor(glyph)) InfoPopup.CloseAll(); };
        var row = Row(title, glyph);
        row.WrapContents = false;
        row.Margin = Padding.Empty;
        body.Controls.Add(row);
        return (card, body);
    }

    public virtual void OnShown() { }

    readonly List<Action> unwatch = new();

    /// <summary>Subscribes to an app event for as long as this page exists (pages are rebuilt when the theme changes).</summary>
    protected void Watch(Action<Action> add, Action<Action> remove, Action handler)
    {
        add(handler);
        unwatch.Add(() => remove(handler));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { foreach (var u in unwatch) u(); unwatch.Clear(); }
        base.Dispose(disposing);
    }
}
