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
            Padding = new Padding(28, 8, 28, 28),
            BackColor = Theme.Background,
        };
        title = new Label { Text = titleText, Font = Theme.Title, ForeColor = Theme.Text, Dock = DockStyle.Top, Height = 64, Padding = new Padding(26, 20, 0, 0), BackColor = Theme.Background };
        Controls.Add(Column);
        Controls.Add(title);
        Column.Resize += (_, _) => Stretch();
        Column.ControlAdded += (_, _) => Stretch();
    }

    protected void Stretch()
    {
        int width = Math.Max(300, Column.ClientSize.Width - Column.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth);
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
        Text = text, AutoSize = true, Font = font ?? Theme.Body, ForeColor = color ?? Theme.Text, Margin = new Padding(0, 2, 0, 6), MaximumSize = new Size(900, 0),
    };

    protected static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = new Padding(0, 6, 0, 0), BackColor = Color.Transparent };
        row.Controls.AddRange(controls);
        return row;
    }

    /// <summary>A card whose content flows top-to-bottom and grows with it.</summary>
    protected static (Card Card, FlowLayoutPanel Body) NewCard(string? heading = null)
    {
        var card = new Card { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 14) };
        var body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Surface, Margin = Padding.Empty };
        card.Controls.Add(body);
        if (heading != null) body.Controls.Add(Caption(heading, Theme.Subtitle));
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
