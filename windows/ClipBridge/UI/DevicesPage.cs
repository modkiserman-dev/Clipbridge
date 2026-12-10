using QRCoder;

namespace ClipBridge;

class DevicesPage : Page
{
    readonly MainForm shell;
    readonly FlowLayoutPanel list;
    readonly Label thisDevice;

    public DevicesPage(MainForm shell) : base("기기")
    {
        this.shell = shell;

        var (mine, mineBody) = NewCard("이 기기");
        thisDevice = Caption("", Theme.Body);
        mineBody.Controls.Add(thisDevice);
        var rename = new FlatButton("이름 변경");
        rename.Click += async (_, _) =>
        {
            string? name = Prompt.Show(FindForm()!, "이 기기의 이름", "다른 기기에 표시될 이름을 입력하세요.", shell.Sync.State.Name);
            if (name == null) return;
            try { await shell.Sync.Rename(name, default); } catch (Exception e) { shell.ShowError("이름을 알리지 못했습니다", e); }
        };
        mineBody.Controls.Add(Row(rename));
        Column.Controls.Add(mine);

        var (devices, devicesBody) = NewCard("연결된 기기");
        devicesBody.Controls.Add(Caption("같은 그룹의 기기끼리 클립보드를 주고받습니다. PC 없이 폰과 태블릿끼리도 연결할 수 있습니다.", Theme.Body, Theme.Muted));
        var add = new FlatButton("기기 추가", primary: true);
        add.Click += (_, _) => shell.ShowAddDevice();
        var join = new FlatButton("다른 기기의 코드 입력");
        join.Click += (_, _) => shell.ShowJoin();
        devicesBody.Controls.Add(Row(add, join));
        list = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 12, 0, 0), BackColor = Theme.Surface };
        devicesBody.Controls.Add(list);
        var leave = new LinkLabel { Text = "이 기기를 그룹에서 빼기", AutoSize = true, LinkColor = Theme.Danger, Margin = new Padding(0, 12, 0, 0) };
        leave.LinkClicked += async (_, _) =>
        {
            if (MessageBox.Show(FindForm(), "이 기기를 현재 그룹에서 빼고 새 그룹을 시작합니다. 다른 기기와 다시 연결하려면 코드를 다시 입력해야 합니다.", "그룹에서 빼기", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            try { await shell.Sync.Leave(default); } catch (Exception e) { shell.ShowError("그룹에서 빼지 못했습니다", e); }
        };
        devicesBody.Controls.Add(leave);
        Column.Controls.Add(devices);

        var (app, appBody) = NewCard("Android 앱 받기");
        appBody.Controls.Add(Caption("폰의 카메라로 아래 QR을 찍으면 최신 ClipBridge 앱(APK)을 내려받습니다. 설치할 때 ‘출처를 알 수 없는 앱’ 허용이 필요할 수 있습니다.", Theme.Body, Theme.Muted));
        var qr = new PictureBox { Size = new Size(180, 180), SizeMode = PictureBoxSizeMode.Zoom, Image = Qr(Updater.ApkDownload), Margin = new Padding(0, 6, 0, 6) };
        appBody.Controls.Add(qr);
        var link = new LinkLabel { Text = "GitHub에서 열기", AutoSize = true, LinkColor = Theme.Accent };
        link.LinkClicked += (_, _) => MainForm.OpenUrl(Updater.ReleasesPage);
        appBody.Controls.Add(link);
        Column.Controls.Add(app);

        shell.Sync.State.Changed += () => shell.OnUi(Fill);
        Fill();
    }

    public static Bitmap Qr(string content)
    {
        using var data = QRCodeGenerator.GenerateQrCode(content, QRCodeGenerator.ECCLevel.M);
        using var png = new PngByteQRCode(data);
        using var stream = new MemoryStream(png.GetGraphic(8));
        return new Bitmap(stream);
    }

    void Fill()
    {
        var state = shell.Sync.State;
        thisDevice.Text = $"{state.Name}  ·  Windows";
        list.SuspendLayout();
        foreach (Control c in list.Controls.Cast<Control>().ToList()) c.Dispose();
        list.Controls.Clear();
        var members = state.Members;
        if (members.Count == 0) list.Controls.Add(Caption("아직 연결된 기기가 없습니다.", Theme.Body, Theme.Muted));
        foreach (var (id, member) in members)
        {
            var row = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 4, 0, 4), BackColor = Theme.Surface };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 40));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var icon = new Label { Text = member.Platform == "windows" ? Theme.IconLaptop : Theme.IconPhone, Font = Theme.BigIcons, AutoSize = true, ForeColor = Theme.Accent, Anchor = AnchorStyles.Left };
            var name = new Label { Text = $"{member.Name}\n{(member.Platform == "windows" ? "Windows" : "Android")} · 마지막 활동 {Theme.Ago(member.LastSeen)}", AutoSize = true, Font = Theme.Body, Anchor = AnchorStyles.Left, Margin = new Padding(4, 0, 24, 0) };
            var remove = FlatButton.Danger("제거");
            remove.Anchor = AnchorStyles.Left;
            string target = id;
            string label = member.Name;
            remove.Click += async (_, _) =>
            {
                if (MessageBox.Show(FindForm(), $"‘{label}’을(를) 그룹에서 제거할까요?\n남은 기기들은 새 암호 키로 자동 전환되고, 제거된 기기는 더 이상 내용을 받을 수 없습니다.", "기기 제거", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
                try { await shell.Sync.Remove(target, default); } catch (Exception e) { shell.ShowError("기기를 제거하지 못했습니다", e); }
            };
            row.Controls.Add(icon, 0, 0);
            row.Controls.Add(name, 1, 0);
            row.Controls.Add(remove, 2, 0);
            list.Controls.Add(row);
        }
        list.ResumeLayout();
    }
}

/// <summary>Simple one-line input dialog.</summary>
static class Prompt
{
    public static string? Show(IWin32Window owner, string title, string message, string value)
    {
        using var form = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Font = Theme.Body, Padding = new Padding(16), BackColor = Theme.Surface };
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        var box = new TextBox { Text = value, Width = 320, MaxLength = 40 };
        var ok = new FlatButton("확인", primary: true) { DialogResult = DialogResult.OK };
        var cancel = new FlatButton("취소") { DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Width = 320, Margin = new Padding(0, 12, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        layout.Controls.Add(new Label { Text = message, AutoSize = true, MaximumSize = new Size(320, 0), Margin = new Padding(0, 0, 0, 8) });
        layout.Controls.Add(box);
        layout.Controls.Add(buttons);
        form.Controls.Add(layout);
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        return form.ShowDialog(owner) == DialogResult.OK && box.Text.Trim().Length > 0 ? box.Text.Trim() : null;
    }
}
