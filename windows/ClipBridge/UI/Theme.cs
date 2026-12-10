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
        Padding = new Padding(24, 20, 24, 20);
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
        using var path = Theme.Round(r, 10);
        using var fill = new SolidBrush(BackColor);
        using var pen = new Pen(Theme.Border);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(pen, path);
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
        Padding = new Padding(12, 5, 12, 5);
        Margin = new Padding(0, 0, 8, 0);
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
}

/// <summary>Sidebar entry: icon + label, highlighted when selected.</summary>
class NavButton : Control
{
    bool selected, hover;
    public string Icon { get; }
    public bool Selected { get => selected; set { selected = value; Invalidate(); } }

    public NavButton(string icon, string text)
    {
        Icon = icon;
        Text = text;
        Height = 42;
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
        var r = new Rectangle(8, 3, Width - 16, Height - 6);
        if (selected || hover)
        {
            using var path = Theme.Round(r, 8);
            using var fill = new SolidBrush(selected ? Theme.AccentSoft : Theme.Hover);
            g.FillPath(fill, path);
        }
        if (selected)
        {
            using var bar = new SolidBrush(Theme.Accent);
            g.FillRectangle(bar, 8, r.Y + 10, 3, r.Height - 20);
        }
        var color = selected ? Theme.Accent : Theme.Text;
        TextRenderer.DrawText(g, Icon, Theme.Icons, new Rectangle(22, 0, 28, Height), color, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, Text, selected ? Theme.Bold : Theme.Body, new Rectangle(56, 0, Width - 60, Height), color, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, r);
    }
}
