using System.Drawing.Drawing2D;

namespace ClipBridge;

static class Theme
{
    public static bool Dark { get; private set; }
    public static Color Background { get; private set; }
    public static Color Surface { get; private set; }
    public static Color Hover { get; private set; }
    public static Color Border { get; private set; }
    public static Color Text { get; private set; }
    public static Color Muted { get; private set; }
    public static Color Accent { get; private set; }
    public static Color AccentHover { get; private set; }
    public static Color AccentPressed { get; private set; }
    public static Color AccentSoft { get; private set; }
    public static Color Danger { get; private set; }
    public static Color Online { get; private set; }
    public static Color Warning { get; private set; }

    static Theme() => Use(false);

    /// <summary>Switches the palette. Controls built afterwards use the new colors.</summary>
    public static void Use(bool dark)
    {
        Dark = dark;
        if (dark)
        {
            Background = Color.FromArgb(28, 28, 32);
            Surface = Color.FromArgb(40, 40, 46);
            Hover = Color.FromArgb(52, 52, 59);
            Border = Color.FromArgb(62, 62, 70);
            Text = Color.FromArgb(236, 236, 240);
            Muted = Color.FromArgb(160, 164, 173);
            Accent = Color.FromArgb(91, 141, 239);
            AccentHover = Color.FromArgb(110, 156, 245);
            AccentPressed = Color.FromArgb(72, 120, 214);
            AccentSoft = Color.FromArgb(37, 50, 78);
            Danger = Color.FromArgb(248, 113, 113);
            Online = Color.FromArgb(34, 197, 94);
            Warning = Color.FromArgb(245, 158, 11);
        }
        else
        {
            Background = Color.FromArgb(245, 246, 248);
            Surface = Color.White;
            Hover = Color.FromArgb(243, 244, 246);
            Border = Color.FromArgb(226, 229, 234);
            Text = Color.FromArgb(24, 28, 36);
            Muted = Color.FromArgb(104, 112, 125);
            Accent = Color.FromArgb(37, 99, 235);
            AccentHover = Color.FromArgb(29, 78, 216);
            AccentPressed = Color.FromArgb(30, 64, 175);
            AccentSoft = Color.FromArgb(232, 240, 254);
            Danger = Color.FromArgb(200, 40, 40);
            Online = Color.FromArgb(22, 163, 74);
            Warning = Color.FromArgb(217, 119, 6);
        }
    }

    /// <summary>True when Windows is set to dark mode for apps.</summary>
    public static bool SystemDark()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch { return false; }
    }

    public static bool Resolve(string mode) => mode switch { "dark" => true, "light" => false, _ => SystemDark() };

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Gives a window a dark or light title bar to match the palette.</summary>
    public static void TitleBar(Form form)
    {
        if (!form.IsHandleCreated) return;
        int value = Dark ? 1 : 0;
        try { DwmSetWindowAttribute(form.Handle, 20, ref value, sizeof(int)); } catch { }
    }

    /// <summary>Colors a dialog and its plain controls with the palette.</summary>
    public static void Style(Form form)
    {
        form.BackColor = Surface;
        form.ForeColor = Text;
        form.HandleCreated += (_, _) => TitleBar(form);
    }

    public static readonly string FontName = "Malgun Gothic";
    public static Font Body = new(FontName, 10f);
    public static Font Small = new(FontName, 9f);
    public static Font Bold = new(FontName, 10f, FontStyle.Bold);
    public static Font Title = new(FontName, 18f, FontStyle.Bold);
    public static Font Subtitle = new(FontName, 12f, FontStyle.Bold);
    public static Font Icons = new(IconFontName(), 12f);
    public static Font BigIcons = new(IconFontName(), 20f);

    static string IconFontName()
    {
        using var fonts = new System.Drawing.Text.InstalledFontCollection();
        return fonts.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
    }

    // Segoe MDL2 / Fluent icon code points.
    public const string IconHome = "", IconDevices = "", IconHistory = "", IconSettings = "", IconAdd = "",
        IconDelete = "", IconCopy = "", IconPin = "", IconSave = "", IconSend = "", IconLaptop = "",
        IconPhone = "", IconLink = "", IconDownload = "", IconClose = "", IconImage = "", IconText = "";

    static float? dpi;
    /// <summary>Converts a size designed at 100% (96 DPI) to the screen's scale.</summary>
    public static int Scale(int px)
    {
        if (dpi == null) { try { using var g = Graphics.FromHwnd(IntPtr.Zero); dpi = g.DpiX / 96f; } catch { dpi = 1f; } }
        return (int)Math.Round(px * dpi.Value);
    }

    /// <summary>Margins or padding designed at 100%, scaled to the screen.</summary>
    public static Padding Pad(int all) => new(Scale(all));
    public static Padding Pad(int left, int top, int right, int bottom) => new(Scale(left), Scale(top), Scale(right), Scale(bottom));
    /// <summary>A size designed at 100%, scaled to the screen.</summary>
    public static Size Dim(int width, int height) => new(Scale(width), Scale(height));
    /// <summary>A position designed at 100%, scaled to the screen.</summary>
    public static Point At(int x, int y) => new(Scale(x), Scale(y));

    static int controlHeight;
    /// <summary>The height of a standard button, so text boxes and sliders line up with buttons.</summary>
    public static int ControlHeight
    {
        get
        {
            if (controlHeight == 0) { using var b = new FlatButton("가"); controlHeight = b.GetPreferredSize(Size.Empty).Height; }
            return controlHeight;
        }
    }

    // Segoe MDL2 / Fluent icons: Folder, Document.
    public const string IconFolder = "\uE8B7", IconFile = "\uE8A5";

    /// <summary>Mixes two colors; amount 0 gives a, 1 gives b.</summary>
    public static Color Blend(Color a, Color b, double amount) => Color.FromArgb(
        (int)Math.Round(a.R + (b.R - a.R) * amount), (int)Math.Round(a.G + (b.G - a.G) * amount), (int)Math.Round(a.B + (b.B - a.B) * amount));

    /// <summary>The first non-transparent background color from this control up through its parents.</summary>
    public static Color SolidBackColor(Control? control)
    {
        for (var c = control; c != null; c = c.Parent)
            if (c.BackColor.A == 255) return c.BackColor;
        return Surface;
    }

    public static GraphicsPath Round(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        int d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static string Ago(long unixMs)
    {
        var span = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(unixMs);
        if (span.TotalSeconds < 60) return "방금";
        if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes}분 전";
        if (span.TotalHours < 24) return $"{(int)span.TotalHours}시간 전";
        return DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToLocalTime().ToString("M월 d일 HH:mm");
    }

    public static Icon AppIcon()
    {
        try { if (Environment.ProcessPath is { } exe && Icon.ExtractAssociatedIcon(exe) is { } icon) return icon; } catch { }
        using var stream = typeof(Theme).Assembly.GetManifestResourceStream("ClipBridge.app.ico");
        return stream != null ? new Icon(stream) : SystemIcons.Application;
    }

    /// <summary>The app icon as a sharp bitmap of the given size (picks the closest frame instead of shrinking 256 px).</summary>
    public static Bitmap Logo(int size)
    {
        using var stream = typeof(Theme).Assembly.GetManifestResourceStream("ClipBridge.app.ico");
        if (stream == null) return new Bitmap(AppIcon().ToBitmap(), size, size);
        using var icon = new Icon(stream, new Size(size * 2, size * 2));
        using var bitmap = icon.ToBitmap();
        var result = new Bitmap(size, size);
        using var g = Graphics.FromImage(result);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(bitmap, 0, 0, size, size);
        return result;
    }

    public static Icon TrayIcon()
    {
        using var stream = typeof(Theme).Assembly.GetManifestResourceStream("ClipBridge.app.ico");
        if (stream == null) return AppIcon();
        // Ask for the small size so Windows does not shrink the 256 px frame into a blur.
        return new Icon(stream, SystemInformation.SmallIconSize);
    }
}

/// <summary>White rounded panel with a thin border.</summary>
class Card : Panel
{
    public Card()
    {
        DoubleBuffered = true;
        BackColor = Theme.Surface;
        Padding = Theme.Pad(24, 20, 24, 20);
        ResizeRedraw = true;
    }

    /// <summary>Keeps the single content panel (and its wrapping labels) as wide as the card.</summary>
    protected override void OnLayout(LayoutEventArgs e)
    {
        if (Controls.Count > 0) Controls[0].Location = new Point(Padding.Left, Padding.Top);
        if (MinimumSize.Width > 0 && Controls.Count > 0)
        {
            int inner = MinimumSize.Width - Padding.Horizontal;
            var content = Controls[0];
            if (content.MinimumSize.Width != inner)
            {
                content.MinimumSize = new Size(inner, 0);
                content.MaximumSize = new Size(inner, 0);
            }
            foreach (Control c in content.Controls)
                if (c is Label { AutoSize: true } l && l.MaximumSize.Width != inner) l.MaximumSize = new Size(inner, 0);
        }
        base.OnLayout(e);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Background);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Theme.Round(r, Theme.Scale(10));
        using var fill = new SolidBrush(BackColor);
        using var pen = new Pen(Theme.Border);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(pen, path);
    }
}

/// <summary>Slider that ignores the mouse wheel and lets the page scroll instead.</summary>
class NoWheelTrackBar : TrackBar
{
    const int WM_MOUSEWHEEL = 0x020A;
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    protected override void WndProc(ref System.Windows.Forms.Message m)
    {
        if (m.Msg == WM_MOUSEWHEEL)
        {
            for (Control? p = Parent; p != null; p = p.Parent)
                if (p is ScrollableControl { AutoScroll: true }) { SendMessage(p.Handle, m.Msg, m.WParam, m.LParam); break; }
            return;
        }
        base.WndProc(ref m);
    }
}

/// <summary>A row of buttons where exactly one is selected, like a segmented control.</summary>
class Segmented : FlowLayoutPanel
{
    readonly List<FlatButton> buttons = new();
    public event Action<int>? Changed;
    public int Selected { get; private set; }

    public Segmented(string[] labels, int selected)
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        WrapContents = false;
        BackColor = Theme.Surface;
        Margin = Theme.Pad(0, 4, 0, 4);
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            var b = new FlatButton(labels[i]) { MinimumSize = Theme.Dim(120, 0), Margin = Theme.Pad(0, 0, 8, 0) };
            b.Click += (_, _) => { if (Selected == index) return; Select(index); Changed?.Invoke(index); };
            buttons.Add(b);
            Controls.Add(b);
        }
        Select(selected);
    }

    void Select(int index)
    {
        Selected = index;
        for (int i = 0; i < buttons.Count; i++)
        {
            bool on = i == index;
            buttons[i].BackColor = on ? Theme.AccentSoft : Theme.Surface;
            buttons[i].ForeColor = on ? Theme.Accent : Theme.Text;
            buttons[i].FlatAppearance.BorderColor = on ? Theme.Accent : Theme.Border;
            buttons[i].Font = on ? Theme.Bold : Theme.Body;
        }
    }
}

/// <summary>Rounded text box drawn like the app's buttons and exactly as tall as them.</summary>
class InputBox : Panel
{
    protected readonly TextBox Box;

    public InputBox(int width, HorizontalAlignment align = HorizontalAlignment.Left, Font? font = null)
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Theme.Surface;
        Margin = Theme.Pad(0, 0, 8, 0);
        Box = new TextBox { BorderStyle = BorderStyle.None, TextAlign = align, Font = font ?? Theme.Body, BackColor = Theme.Background, ForeColor = Theme.Text };
        Controls.Add(Box);
        Size = new Size(width, Theme.ControlHeight);
        Box.TextChanged += (_, e) => OnTextChanged(e);
        Box.Enter += (_, _) => Invalidate();
        Box.Leave += (_, _) => Invalidate();
        Click += (_, _) => Box.Focus();
        Cursor = Cursors.IBeam;
    }

    public override string Text { get => Box?.Text ?? ""; set { if (Box != null) Box.Text = value; } }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (Box == null) return; // Layout already runs while the constructor sets the size.
        int pad = Theme.Scale(10);
        Box.Width = Math.Max(10, Width - pad * 2);
        Box.Location = new Point(pad, (Height - Box.Height) / 2);
    }

    /// <summary>Shows grey hint text while the box is empty.</summary>
    public string Placeholder { get => Box.PlaceholderText; set => Box.PlaceholderText = value; }
    /// <summary>Shows dots instead of the characters, for secrets such as an access token.</summary>
    public bool Secret { get => Box.UseSystemPasswordChar; set => Box.UseSystemPasswordChar = value; }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Paint the corners outside the rounded border in the color actually behind the box.
        // Rows are transparent, and clearing with a transparent color leaves the corners black.
        e.Graphics.Clear(Theme.SolidBackColor(Parent));
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), Theme.Scale(6));
        using var fill = new SolidBrush(Theme.Background);
        using var pen = new Pen(Box != null && Box.Focused ? Theme.Accent : Theme.Border);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(pen, path);
    }
}

/// <summary>Rounded box with a centered number that can be typed in (0 to max).</summary>
class NumberBox : InputBox
{
    readonly int max;
    int value;
    public event Action<int>? Changed;
    public int Value { get => value; set { this.value = Math.Clamp(value, 0, max); if (Box.Text != this.value.ToString()) Box.Text = this.value.ToString(); } }

    public NumberBox(int value, int max) : base(Theme.Scale(56), HorizontalAlignment.Center, Theme.Bold)
    {
        this.max = max;
        Box.MaxLength = max.ToString().Length;
        Value = value;
        Box.KeyPress += (_, e) => { if (!char.IsDigit(e.KeyChar) && !char.IsControl(e.KeyChar)) e.Handled = true; };
        Box.TextChanged += (_, _) =>
        {
            if (!int.TryParse(Box.Text, out int n)) return;
            if (n > this.max) { Box.Text = this.max.ToString(); Box.SelectionStart = Box.Text.Length; return; }
            if (n == this.value) return;
            this.value = n;
            Changed?.Invoke(n);
        };
        Box.Leave += (_, _) => { if (!int.TryParse(Box.Text, out _)) Box.Text = this.value.ToString(); };
    }
}

/// <summary>A flat slider: thin track, round thumb, centered vertically. Ignores the mouse wheel, so the page scrolls instead.</summary>
class FlatSlider : Control
{
    int value, maximum = 100;
    bool dragging;
    public event EventHandler? ValueChanged;
    public int Maximum { get => maximum; set { maximum = Math.Max(1, value); Value = this.value; Invalidate(); } }
    public int Value
    {
        get => value;
        set
        {
            int v = Math.Clamp(value, 0, maximum);
            if (v == this.value) return;
            this.value = v;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public FlatSlider()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        Height = Theme.ControlHeight;
    }

    int Radius => Theme.Scale(8);

    int ValueAt(int x)
    {
        int left = Radius, width = Math.Max(1, Width - Radius * 2);
        return (int)Math.Round((x - left) * (double)maximum / width);
    }

    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); if (e.Button == MouseButtons.Left) { dragging = true; Value = ValueAt(e.X); } }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (dragging) Value = ValueAt(e.X); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragging = false; }
    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.KeyCode)
        {
            case Keys.Left: case Keys.Down: Value -= 1; break;
            case Keys.Right: case Keys.Up: Value += 1; break;
            case Keys.PageDown: Value -= 5; break;
            case Keys.PageUp: Value += 5; break;
            case Keys.Home: Value = 0; break;
            case Keys.End: Value = maximum; break;
        }
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int r = Radius, mid = Height / 2, track = Math.Max(2, Theme.Scale(4));
        int left = r, right = Width - r;
        int x = left + (int)Math.Round((right - left) * (double)value / maximum);
        using (var rest = new Pen(Theme.Border, track) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(rest, left, mid, right, mid);
        using (var done = new Pen(Theme.Accent, track) { StartCap = LineCap.Round, EndCap = LineCap.Round }) if (x > left) g.DrawLine(done, left, mid, x, mid);
        using var thumb = new SolidBrush(Theme.Accent);
        g.FillEllipse(thumb, x - r, mid - r, r * 2, r * 2);
        if (Focused) { using var ring = new Pen(Theme.AccentSoft, Theme.Scale(3)); g.DrawEllipse(ring, x - r - 2, mid - r - 2, r * 2 + 4, r * 2 + 4); }
    }
}

/// <summary>
/// A connected device shown like an app icon: green when online, red when not, name underneath.
/// When selectable (choosing where to send files), a click toggles it and a selected tile gets an accent border,
/// a tinted background and a check mark.
/// </summary>
class DeviceTile : Control
{
    readonly string icon;
    readonly bool online;
    readonly bool selectable;
    readonly ThemedToolTip tip = new();
    bool selected, hover;
    public string DeviceId { get; }
    public event Action? SelectedChanged;

    public bool Selected
    {
        get => selected;
        set
        {
            if (selected == value) return;
            selected = value;
            AccessibleDescription = selected ? "선택됨" : null;
            Invalidate();
            SelectedChanged?.Invoke();
        }
    }

    public DeviceTile(string name, bool windows, bool online, string detail, string deviceId = "", bool selectable = false)
    {
        Text = name;
        DeviceId = deviceId;
        icon = windows ? Theme.IconLaptop : Theme.IconPhone;
        this.online = online;
        this.selectable = selectable;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = Theme.Dim(104, 92);
        Margin = Theme.Pad(0, 4, 8, 4);
        AccessibleName = $"{name}, {(online ? "연결됨" : "연결 끊김")}";
        tip.SetToolTip(this, $"{name}\n{(online ? "연결됨" : "연결 끊김")} · {detail}" + (selectable ? "\n눌러서 선택하거나 선택을 해제합니다." : ""));
        if (selectable)
        {
            Cursor = Cursors.Hand;
            TabStop = true;
            AccessibleRole = AccessibleRole.CheckButton;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) tip.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnMouseClick(MouseEventArgs e) { if (selectable && e.Button == MouseButtons.Left) Selected = !Selected; base.OnMouseClick(e); }
    protected override void OnKeyDown(KeyEventArgs e) { if (selectable && e.KeyCode is Keys.Space or Keys.Enter) Selected = !Selected; base.OnKeyDown(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var behind = Theme.SolidBackColor(Parent);
        g.Clear(behind);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int inset = Theme.Scale(2);
        var box = new Rectangle(inset, inset, Width - 1 - inset * 2, Height - 1 - inset * 2);
        if (selectable && (selected || hover))
        {
            using var path = Theme.Round(box, Theme.Scale(10));
            using var fill = new SolidBrush(selected ? Theme.AccentSoft : Theme.Hover);
            g.FillPath(fill, path);
            if (selected) { using var pen = new Pen(Theme.Accent, Math.Max(2, Theme.Scale(2))); g.DrawPath(pen, path); }
        }
        if (selectable && Focused && ShowFocusCues && !selected)
        {
            using var path = Theme.Round(box, Theme.Scale(10));
            using var pen = new Pen(Theme.Accent, 1f) { DashStyle = DashStyle.Dot };
            g.DrawPath(pen, path);
        }
        using var big = new Font(Theme.Icons.FontFamily, 26f);
        int iconBottom = Theme.Scale(58);
        TextRenderer.DrawText(g, icon, big, new Rectangle(0, Theme.Scale(6), Width, iconBottom - Theme.Scale(6)), online ? Theme.Online : Theme.Danger, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, Text, selected ? Theme.Bold : Theme.Small, new Rectangle(Theme.Scale(6), iconBottom, Width - Theme.Scale(12), Height - iconBottom - Theme.Scale(6)), selected ? Theme.Accent : Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        if (selectable && selected)
        {
            // A check mark badge in the top-right corner, so the choice is visible at a glance.
            int d = Theme.Scale(20), m = Theme.Scale(7);
            var badge = new Rectangle(Width - d - m, m, d, d);
            using var fill = new SolidBrush(Theme.Accent);
            g.FillEllipse(fill, badge);
            using var check = new Font(Theme.Icons.FontFamily, 8f, FontStyle.Bold);
            TextRenderer.DrawText(g, "\uE73E", check, badge, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }
}

/// <summary>Flat button in the accent color (primary) or outlined (secondary).</summary>
class FlatButton : Button
{
    public FlatButton(string text, bool primary = false)
    {
        Text = text;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FlatStyle = FlatStyle.Flat;
        Font = primary ? Theme.Bold : Theme.Body;
        Padding = Theme.Pad(12, 5, 12, 5);
        Margin = Theme.Pad(0, 0, 8, 0);
        Cursor = Cursors.Hand;
        UseVisualStyleBackColor = false;
        if (primary)
        {
            BackColor = Theme.Accent;
            ForeColor = Color.White;
            FlatAppearance.BorderSize = 0;
            FlatAppearance.MouseOverBackColor = Theme.AccentHover;
            FlatAppearance.MouseDownBackColor = Theme.AccentPressed;
        }
        else
        {
            BackColor = Theme.Surface;
            ForeColor = Theme.Text;
            FlatAppearance.BorderColor = Theme.Border;
            FlatAppearance.MouseOverBackColor = Theme.Hover;
        }
    }

    public static FlatButton Danger(string text)
    {
        var b = new FlatButton(text) { ForeColor = Theme.Danger };
        return b;
    }

    // Drawn by hand as a rounded box. The native flat button is square and draws a
    // rectangular focus/default frame, which showed up around and behind rounded shapes.
    bool hover, pressed;

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { if (!Enabled) hover = pressed = false; Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var behind = Theme.SolidBackColor(Parent);
        g.Clear(behind);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var fill = BackColor;
        if (Enabled && pressed && !FlatAppearance.MouseDownBackColor.IsEmpty) fill = FlatAppearance.MouseDownBackColor;
        else if (Enabled && (hover || pressed) && !FlatAppearance.MouseOverBackColor.IsEmpty) fill = FlatAppearance.MouseOverBackColor;
        if (!Enabled) fill = Theme.Blend(fill, behind, 0.5);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = Theme.Round(r, Theme.Scale(6)))
        {
            using var brush = new SolidBrush(fill);
            g.FillPath(brush, path);
            if (FlatAppearance.BorderSize > 0)
            {
                using var pen = new Pen(Enabled ? FlatAppearance.BorderColor : Theme.Blend(FlatAppearance.BorderColor, behind, 0.5));
                g.DrawPath(pen, path);
            }
        }
        if (Focused && ShowFocusCues)
        {
            using var ring = Theme.Round(Rectangle.Inflate(r, -2, -2), Theme.Scale(5));
            using var pen = new Pen(Theme.Accent, 1.5f);
            g.DrawPath(pen, ring);
        }
        var text = Enabled ? ForeColor : Theme.Blend(ForeColor, fill, 0.5);
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }
}

/// <summary>Sidebar entry: icon + label, highlighted when selected.</summary>
class NavButton : Control
{
    bool selected, hover;
    public string Icon { get; }
    public bool Selected { get => selected; set { selected = value; Invalidate(); } }

    /// <summary>Where the label starts; the sidebar is made wide enough for the longest label.</summary>
    public static int TextLeft => Theme.Scale(56);
    public int PreferredWidth => TextLeft + TextRenderer.MeasureText(Text, Theme.Bold).Width + Theme.Scale(20);

    public NavButton(string icon, string text)
    {
        Icon = icon;
        Text = text;
        Height = Theme.Scale(42);
        Dock = DockStyle.Top;
        Cursor = Cursors.Hand;
        DoubleBuffered = true;
        Font = Theme.Body;
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleName = text;
        TabStop = true;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode is Keys.Enter or Keys.Space) OnClick(EventArgs.Empty); base.OnKeyDown(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        int edge = Theme.Scale(8);
        var r = new Rectangle(edge, Theme.Scale(3), Width - edge * 2, Height - Theme.Scale(6));
        if (selected || hover)
        {
            using var path = Theme.Round(r, Theme.Scale(8));
            using var fill = new SolidBrush(selected ? Theme.AccentSoft : Theme.Hover);
            g.FillPath(fill, path);
        }
        if (selected)
        {
            using var bar = new SolidBrush(Theme.Accent);
            g.FillRectangle(bar, edge, r.Y + Theme.Scale(10), Math.Max(2, Theme.Scale(3)), r.Height - Theme.Scale(20));
        }
        var color = selected ? Theme.Accent : Theme.Text;
        TextRenderer.DrawText(g, Icon, Theme.Icons, new Rectangle(Theme.Scale(22), 0, Theme.Scale(28), Height), color, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, Text, selected ? Theme.Bold : Theme.Body, new Rectangle(TextLeft, 0, Width - TextLeft - Theme.Scale(4), Height), color, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, r);
    }
}

/// <summary>Borderless round refresh button, like a browser's: the Material "refresh" icon, with a round highlight on hover.</summary>
class RefreshButton : Control
{
    /// <summary>
    /// The "refresh" icon from Google's Material Icons (github.com/google/material-design-icons, Apache License 2.0),
    /// in its 24 x 24 grid. The same icon the Android app shows.
    /// </summary>
    static GraphicsPath Icon()
    {
        var path = new GraphicsPath(FillMode.Winding);
        path.AddBezier(17.65f, 6.35f, 16.2f, 4.9f, 14.21f, 4f, 12f, 4f);
        path.AddBezier(12f, 4f, 7.58f, 4f, 4.01f, 7.58f, 4.01f, 12f);
        path.AddBezier(4.01f, 12f, 4.01f, 16.42f, 7.58f, 20f, 12f, 20f);
        path.AddBezier(12f, 20f, 15.73f, 20f, 18.84f, 17.45f, 19.73f, 14f);
        path.AddLine(19.73f, 14f, 17.65f, 14f);
        path.AddBezier(17.65f, 14f, 16.83f, 16.33f, 14.61f, 18f, 12f, 18f);
        path.AddBezier(12f, 18f, 8.69f, 18f, 6f, 15.31f, 6f, 12f);
        path.AddBezier(6f, 12f, 6f, 8.69f, 8.69f, 6f, 12f, 6f);
        path.AddBezier(12f, 6f, 13.66f, 6f, 15.14f, 6.69f, 16.22f, 7.78f);
        path.AddLine(16.22f, 7.78f, 13f, 11f);
        path.AddLine(13f, 11f, 20f, 11f);
        path.AddLine(20f, 11f, 20f, 4f);
        path.AddLine(20f, 4f, 17.65f, 6.35f);
        path.CloseFigure();
        return path;
    }

    bool hover, pressed;

    public RefreshButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(Theme.Scale(36), Theme.Scale(36));
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleName = "연결 새로고침";
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { if (!Enabled) hover = pressed = false; Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnKeyDown(KeyEventArgs e) { if (Enabled && e.KeyCode is Keys.Enter or Keys.Space) OnClick(EventArgs.Empty); base.OnKeyDown(e); }
    protected override void OnClick(EventArgs e) { if (Enabled) base.OnClick(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var behind = Theme.SolidBackColor(Parent);
        g.Clear(behind);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var circle = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        if (Enabled && (hover || pressed))
        {
            using var fill = new SolidBrush(pressed ? Theme.Blend(Theme.Hover, Theme.Text, 0.12) : Theme.Hover);
            g.FillEllipse(fill, circle);
        }
        if (Focused && ShowFocusCues)
        {
            using var ring = new Pen(Theme.Accent, 1.5f);
            g.DrawEllipse(ring, RectangleF.Inflate(circle, -1, -1));
        }

        var color = Enabled ? Theme.Text : Theme.Blend(Theme.Text, behind, 0.6);
        float size = Theme.Scale(22);
        using var icon = Icon();
        using var place = new Matrix();
        place.Translate((Width - size) / 2f, (Height - size) / 2f);
        place.Scale(size / 24f, size / 24f);
        icon.Transform(place);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, icon);
    }
}
