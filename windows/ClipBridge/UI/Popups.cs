using System.Drawing.Drawing2D;

namespace ClipBridge;

/// <summary>A hover tooltip drawn in the app's colors (dark in dark mode) instead of the pale system one.</summary>
class ThemedToolTip : ToolTip
{
    static readonly TextFormatFlags Flags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

    public ThemedToolTip()
    {
        OwnerDraw = true;
        InitialDelay = 400;
        ReshowDelay = 100;
        AutoPopDelay = 10_000;
        Popup += (_, e) =>
        {
            string text = (e.AssociatedControl != null ? GetToolTip(e.AssociatedControl) : null) ?? "";
            var size = TextRenderer.MeasureText(text, Theme.Small, new Size(Theme.Scale(360), int.MaxValue), Flags);
            e.ToolTipSize = new Size(size.Width + Theme.Scale(20), size.Height + Theme.Scale(14));
        };
        Draw += (_, e) =>
        {
            using var fill = new SolidBrush(Theme.Dark ? Theme.Hover : Theme.Surface);
            e.Graphics.FillRectangle(fill, e.Bounds);
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
            var inner = Rectangle.Inflate(e.Bounds, -Theme.Scale(10), -Theme.Scale(7));
            TextRenderer.DrawText(e.Graphics, e.ToolTipText, Theme.Small, inner, Theme.Text, Flags);
        };
    }
}

/// <summary>
/// The explanation behind an ⓘ button. It is drawn inside the app window, as a rounded card in the app's colors,
/// so it can never stay on screen over other windows. It closes when the pointer leaves the ⓘ (unless it was clicked),
/// on any click elsewhere, the mouse wheel, Esc, switching pages, switching to another window or minimizing.
/// </summary>
sealed class InfoPopup : Control, IMessageFilter
{
    const int WM_KEYDOWN = 0x0100, WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_MBUTTONDOWN = 0x0207, WM_MOUSEWHEEL = 0x020A, WM_NCLBUTTONDOWN = 0x00A1;
    static readonly TextFormatFlags Flags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
    static InfoPopup? current;

    readonly Form form;
    Control? anchor;
    bool filtering;
    /// <summary>Opened by a click: stays open when the pointer leaves the ⓘ.</summary>
    public bool Pinned { get; private set; }

    InfoPopup(Form form)
    {
        this.form = form;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Visible = false;
        Font = Theme.Small;
        form.Deactivate += OnFormChanged;
        form.Resize += OnFormChanged;
        form.VisibleChanged += OnFormChanged;
    }

    void OnFormChanged(object? sender, EventArgs e) => Close();

    /// <summary>True when the explanation for this ⓘ is on screen.</summary>
    public static bool IsOpenFor(Control anchor) => current is { IsDisposed: false, Visible: true } p && p.anchor == anchor;
    public static bool IsPinnedFor(Control anchor) => IsOpenFor(anchor) && current!.Pinned;

    /// <summary>Shows the text just below <paramref name="anchor"/>, kept inside the window.</summary>
    public static void Open(Control anchor, string text, bool pinned)
    {
        var form = anchor.FindForm();
        if (form == null || !anchor.Visible) return;
        if (current == null || current.IsDisposed || current.form != form)
        {
            current?.Dispose();
            current = new InfoPopup(form);
        }
        var p = current;
        if (p.Parent != form) form.Controls.Add(p);
        p.anchor = anchor;
        p.Pinned = pinned;
        p.Text = text;
        p.BackColor = Theme.Dark ? Theme.Hover : Theme.Surface;
        p.Place();
        p.Visible = true;
        p.BringToFront();
        p.Filter(true);
    }

    /// <summary>Closes the explanation, wherever it is.</summary>
    public static void CloseAll() => current?.Close();

    void Place()
    {
        int pad = Theme.Scale(14), margin = Theme.Scale(12);
        int maxWidth = Math.Max(Theme.Scale(160), Math.Min(Theme.Scale(440), form.ClientSize.Width - margin * 2));
        var text = TextRenderer.MeasureText(Text, Font, new Size(maxWidth - pad * 2, int.MaxValue), Flags);
        var size = new Size(Math.Min(maxWidth, text.Width + pad * 2 + Theme.Scale(2)), text.Height + Theme.Scale(12) * 2);
        var below = form.PointToClient(anchor!.PointToScreen(new Point(0, anchor.Height + Theme.Scale(6))));
        int x = Math.Clamp(below.X - Theme.Scale(8), margin, Math.Max(margin, form.ClientSize.Width - size.Width - margin));
        int y = below.Y;
        // Not enough room underneath: show it above the ⓘ instead.
        if (y + size.Height > form.ClientSize.Height - margin)
            y = Math.Max(margin, form.PointToClient(anchor.PointToScreen(Point.Empty)).Y - size.Height - Theme.Scale(6));
        Bounds = new Rectangle(new Point(x, y), size);
        using var shape = Theme.Round(new Rectangle(0, 0, Width, Height), Theme.Scale(8));
        Region = new Region(shape);
    }

    void Close()
    {
        Filter(false);
        if (!IsDisposed && Visible) Visible = false;
        Pinned = false;
    }

    void Filter(bool on)
    {
        if (on == filtering) return;
        filtering = on;
        if (on) Application.AddMessageFilter(this); else Application.RemoveMessageFilter(this);
    }

    public bool PreFilterMessage(ref System.Windows.Forms.Message m)
    {
        if (!Visible) return false;
        switch (m.Msg)
        {
            case WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_NCLBUTTONDOWN:
                // A click on the ⓘ itself is left to its own handler, which toggles the explanation.
                if (anchor != null && !anchor.IsDisposed && anchor.IsHandleCreated && m.HWnd == anchor.Handle) return false;
                if (m.HWnd == Handle) return false;
                Close();
                break;
            case WM_MOUSEWHEEL:
                Close();
                break;
            case WM_KEYDOWN when (Keys)(int)m.WParam == Keys.Escape:
                Close();
                return true;
        }
        return false;
    }

    protected override void OnClick(EventArgs e) { Close(); base.OnClick(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        using var path = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), Theme.Scale(8));
        using var pen = new Pen(Theme.Dark ? Theme.Blend(Theme.Border, Theme.Text, 0.15) : Theme.Border);
        g.DrawPath(pen, path);
        int pad = Theme.Scale(14);
        var inner = new Rectangle(pad, Theme.Scale(12), Width - pad * 2, Height - Theme.Scale(12) * 2);
        TextRenderer.DrawText(g, Text, Font, inner, Theme.Text, Flags);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Filter(false);
            form.Deactivate -= OnFormChanged;
            form.Resize -= OnFormChanged;
            form.VisibleChanged -= OnFormChanged;
        }
        if (current == this) current = null;
        base.Dispose(disposing);
    }
}
