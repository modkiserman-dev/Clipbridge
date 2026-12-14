using System.Diagnostics;

namespace ClipBridge;

class SettingsPage : Page
{
    readonly MainForm shell;
    readonly Label versionLabel;
    readonly InputBox server = new(Theme.Scale(320)) { Placeholder = "서버 주소" };
    readonly InputBox token = new(Theme.Scale(320)) { Placeholder = "접근 토큰 (없으면 비워 두기)", Secret = true };

    readonly FlowLayoutPanel list;
    readonly Label thisDevice;

    public SettingsPage(MainForm shell) : base("설정")
    {
        this.shell = shell;
        var s = shell.Settings;

        var (devices, devicesBody) = NewCard("기기");
        thisDevice = Caption("", Theme.Body);
        var rename = new FlatButton("이름 변경");
        rename.Click += async (_, _) =>
        {
            string? name = Prompt.Show(FindForm()!, "이 기기의 이름", "다른 기기에 표시될 이름을 입력하세요.", shell.Sync.State.Name);
            if (name == null) return;
            try { await shell.Sync.Rename(name, default); } catch (Exception e) { shell.ShowError("이름을 알리지 못했습니다", e); }
        };
        devicesBody.Controls.Add(Row(thisDevice, rename));
        devicesBody.Controls.Add(Caption("같은 그룹의 기기끼리 클립보드를 주고받습니다. PC 없이 폰과 태블릿끼리도 연결할 수 있습니다.", Theme.Body, Theme.Muted));
        var add = new FlatButton("기기 추가", primary: true);
        add.Click += (_, _) => shell.ShowAddDevice();
        var join = new FlatButton("다른 기기의 코드 입력");
        join.Click += (_, _) => shell.ShowJoin();
        devicesBody.Controls.Add(Row(add, join));
        list = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Theme.Pad(0, 12, 0, 0), BackColor = Theme.Surface };
        devicesBody.Controls.Add(list);
        Column.Controls.Add(devices);

        var (general, generalBody) = NewCard("일반");
        generalBody.Controls.Add(Toggle("Windows를 시작할 때 자동 실행", "작업 표시줄 아이콘으로 조용히 시작합니다.", AppSettings.StartWithWindows, v =>
        {
            try { AppSettings.StartWithWindows = v; } catch (Exception e) { shell.ShowError("자동 실행을 설정하지 못했습니다", e); }
        }));
        generalBody.Controls.Add(Toggle("창을 닫아도 작업 표시줄에서 계속 실행", "끄면 오른쪽 위 X를 눌렀을 때 프로그램이 완전히 종료되어 더 이상 주고받지 않습니다.", s.CloseToTray, v => { s.CloseToTray = v; s.Save(); }));
        generalBody.Controls.Add(Toggle("민감한 내용은 보내지 않기", "비밀번호 관리자처럼 ‘민감한 내용’이라고 표시해서 복사하는 앱의 내용은 다른 기기로 보내지도, 기록에 남기지도 않습니다. Windows 클립보드 기록과 같은 기준입니다.", s.SkipSensitive, v => { s.SkipSensitive = v; s.Save(); }));
        generalBody.Controls.Add(Toggle("받았을 때 알림 표시", "다른 기기에서 보낸 항목이 도착하면 화면 오른쪽 아래에 알려 줍니다.", s.ShowNotifications, v => { s.ShowNotifications = v; s.Save(); }));
        var modes = new[] { ("light", "밝게"), ("system", "시스템 설정"), ("dark", "어둡게") };
        var theme = new Segmented(modes.Select(m => m.Item2).ToArray(), Math.Max(0, Array.FindIndex(modes, m => m.Item1 == s.ThemeMode)));
        theme.Changed += index =>
        {
            s.ThemeMode = modes[index].Item1;
            s.Save();
            BeginInvoke(shell.ApplyTheme); // Rebuilds the window, including this page.
        };
        generalBody.Controls.Add(Caption("화면 모드", Theme.Bold));
        generalBody.Controls.Add(theme);
        Column.Controls.Add(general);

        var (clip, clipBody) = NewCard("클립보드 기록");
        clipBody.Controls.Add(Toggle("클립보드 기록 저장", "주고받은 텍스트와 이미지를 이 PC에 보관합니다. 고정한 항목은 개수와 상관없이 남습니다.", s.SaveHistory, v => { s.SaveHistory = v; s.Save(); }));
        clipBody.Controls.Add(LimitRow(Theme.IconText, "텍스트", s.HistoryTexts, v => { s.HistoryTexts = v; s.Save(); shell.History.Enforce(); }));
        clipBody.Controls.Add(LimitRow(Theme.IconImage, "이미지", s.HistoryImages, v => { s.HistoryImages = v; s.Save(); shell.History.Enforce(); }));
        Column.Controls.Add(clip);

        var (files, filesBody) = NewCard("받은 파일");
        var folderLabel = Caption("", Theme.Body);
        void ShowFolder() => folderLabel.Text = "저장 위치: " + FileTransfer.Folder;
        ShowFolder();
        filesBody.Controls.Add(folderLabel);
        var change = new FlatButton("변경…");
        change.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "받은 파일을 저장할 폴더", UseDescriptionForTitle = true, SelectedPath = FileTransfer.Folder, ShowNewFolderButton = true };
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK || string.IsNullOrEmpty(dialog.SelectedPath)) return;
            try
            {
                // Checks that files can be written there before switching.
                string probe = Path.Combine(dialog.SelectedPath, ".clipbridge-" + Guid.NewGuid().ToString("N"));
                File.WriteAllBytes(probe, Array.Empty<byte>());
                File.Delete(probe);
            }
            catch (Exception e) { shell.ShowError("이 폴더에는 파일을 저장할 수 없습니다", e); return; }
            s.DownloadFolder = dialog.SelectedPath;
            s.Save();
            FileTransfer.CustomFolder = s.DownloadFolder;
            ShowFolder();
        };
        var defaultFolder = new FlatButton("기본값");
        defaultFolder.Click += (_, _) => { s.DownloadFolder = null; s.Save(); FileTransfer.CustomFolder = null; ShowFolder(); };
        var openFolder = new FlatButton("폴더 열기");
        openFolder.Click += (_, _) => FileTransfer.OpenFolder();
        filesBody.Controls.Add(Row(change, defaultFolder, openFolder));
        Column.Controls.Add(files);

        var (secret, secretBody) = NewCard("시크릿 모드");
        secretBody.Controls.Add(Toggle("클립보드 시크릿 모드", "홈 화면에서 ‘최근 항목’ 칸을 없앱니다. 복사와 기록은 그대로 됩니다.", s.HidePreview, v => { s.HidePreview = v; s.Save(); }));
        secretBody.Controls.Add(Toggle("파일 시크릿 모드", "파일 공유 화면에서 받은 파일 칸을 없애고, 상태 줄과 알림에도 파일 이름을 표시하지 않습니다. 파일은 그대로 저장되고, ‘받은 파일 폴더 열기’ 버튼은 그대로 남습니다.", s.HideFiles, v => { s.HideFiles = v; s.Save(); }));
        Column.Controls.Add(secret);

        var (update, updateBody) = NewCard("업데이트");
        versionLabel = Caption($"현재 버전 {Updater.Current}", Theme.Body);
        updateBody.Controls.Add(versionLabel);
        updateBody.Controls.Add(Toggle("시작할 때 업데이트 확인", "새 버전이 나오면 창 위쪽에 알려 줍니다.", s.CheckUpdates, v => { s.CheckUpdates = v; s.Save(); }));
        var check = new FlatButton("지금 확인");
        check.Click += async (_, _) => await shell.CheckForUpdates(manual: true);
        var releases = new FlatButton("GitHub 릴리스 페이지");
        releases.Click += (_, _) => MainForm.OpenUrl(Updater.ReleasesPage);
        updateBody.Controls.Add(Row(check, releases));
        Column.Controls.Add(update);

        var (advanced, advancedBody) = NewCard("고급");
        advancedBody.Controls.Add(Caption("중계 서버(ntfy) 주소와, 서버가 요구할 때 쓰는 접근 토큰입니다. 내용은 기기에서 암호화되므로 서버는 내용을 볼 수 없습니다. 주소를 바꾸면 이 기기는 그룹에서 빠지고, 다른 기기들도 같은 주소를 입력한 뒤 다시 연결해야 합니다. 토큰만 바꿀 때는 그룹이 그대로입니다.", Theme.Body, Theme.Muted));
        server.Text = shell.Sync.State.Group.Server;
        token.Text = shell.Sync.State.Token ?? "";
        var apply = new FlatButton("적용");
        apply.Click += async (_, _) =>
        {
            string value;
            string? newToken;
            try { value = Group.CheckServer(server.Text); }
            catch (Exception e) { shell.ShowError("서버 주소가 올바르지 않습니다", e); return; }
            try { newToken = NtfyRelay.CheckToken(token.Text); }
            catch (Exception e) { shell.ShowError("접근 토큰이 올바르지 않습니다", e); return; }
            bool serverChanged = value != shell.Sync.State.Group.Server;
            if (!serverChanged && newToken == shell.Sync.State.Token) return;
            if (serverChanged && MessageBox.Show(FindForm(), "서버를 바꾸면 이 기기는 현재 그룹에서 빠집니다. 계속할까요?", "서버 변경", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            if (serverChanged)
            {
                try { await shell.Sync.ChangeServer(value, default, newToken); } catch (Exception e) { shell.ShowError("서버를 바꾸지 못했습니다", e); }
            }
            else
            {
                shell.Sync.State.SetToken(newToken);
                shell.Sync.Reconnect(); // The same group, now with the new token.
            }
        };
        var reset = new FlatButton("기본값");
        reset.Click += (_, _) => { server.Text = Group.DefaultServer; token.Text = ""; };
        advancedBody.Controls.Add(Row(server, apply, reset));
        var tokenRow = Row(token);
        tokenRow.Margin = new Padding(0, Theme.Scale(8), 0, 0);
        advancedBody.Controls.Add(tokenRow);
        var folder = new FlatButton("데이터·로그 폴더 열기");
        folder.Click += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.Root}\"") { UseShellExecute = true });
        advancedBody.Controls.Add(Row(folder));
        Column.Controls.Add(advanced);

        var (about, aboutBody) = NewCard("정보");
        aboutBody.Controls.Add(Caption("ClipBridge는 PC, 폰, 태블릿 사이에서 클립보드를 주고받는 오픈소스 앱입니다. 전송 내용은 그룹 키로 종단간 암호화됩니다.", Theme.Body, Theme.Muted));
        var source = new LinkLabel { Text = "github.com/" + Updater.Repository, AutoSize = true, LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent };
        source.LinkClicked += (_, _) => MainForm.OpenUrl("https://github.com/" + Updater.Repository);
        aboutBody.Controls.Add(source);
        Column.Controls.Add(about);

        Watch(h => shell.Sync.State.Changed += h, h => shell.Sync.State.Changed -= h, () => shell.OnUi(FillDevices));
        FillDevices();
    }

    /// <summary>Icon and label, then a slider (0 to 50) with a number box on its right; either one can be used.</summary>
    /// <summary>Icon, name, slider, number box and unit on one line, all centered on the same height.</summary>
    static Control LimitRow(string icon, string label, int value, Action<int> changed)
    {
        int h = Theme.ControlHeight;
        var row = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 5, RowCount = 1, Margin = new Padding(0, Theme.Scale(6), 0, 0), BackColor = Theme.Surface, Padding = Theme.Pad(0) };
        row.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
        foreach (int w in new[] { Theme.Scale(28), Theme.Scale(64), Theme.Scale(280), Theme.Scale(56), Theme.Scale(32) })
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, w + (w == Theme.Scale(280) ? Theme.Scale(16) : 0)));
        Label Cell(string text, Font font, Color color) => new() { Text = text, Font = font, ForeColor = color, AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = Theme.Pad(0), UseCompatibleTextRendering = false };
        var glyph = Cell(icon, Theme.Icons, Theme.Muted);
        var name = Cell(label, Theme.Body, Theme.Text);
        var slider = new FlatSlider { Maximum = History.MaxPerKind, Value = Math.Clamp(value, 0, History.MaxPerKind), Width = Theme.Scale(280), Height = h, Margin = new Padding(0, 0, Theme.Scale(16), 0), Anchor = AnchorStyles.Left };
        var number = new NumberBox(slider.Value, History.MaxPerKind) { Margin = Theme.Pad(0), Anchor = AnchorStyles.Left };
        var unit = Cell("개", Theme.Body, Theme.Muted);
        unit.Padding = new Padding(Theme.Scale(6), 0, 0, 0);
        var save = new System.Windows.Forms.Timer { Interval = 400 };
        save.Tick += (_, _) => { save.Stop(); changed(number.Value); };
        slider.ValueChanged += (_, _) => { number.Value = slider.Value; save.Stop(); save.Start(); };
        number.Changed += n => { if (slider.Value != n) slider.Value = n; save.Stop(); save.Start(); };
        row.Disposed += (_, _) => save.Dispose();
        row.Controls.Add(glyph, 0, 0);
        row.Controls.Add(name, 1, 0);
        row.Controls.Add(slider, 2, 0);
        row.Controls.Add(number, 3, 0);
        row.Controls.Add(unit, 4, 0);
        return row;
    }

    void FillDevices()
    {
        if (IsDisposed) return;
        var state = shell.Sync.State;
        thisDevice.Text = $"이 기기: {state.Name} (Windows)";
        thisDevice.Margin = Theme.Pad(0, 8, 12, 0);
        list.SuspendLayout();
        foreach (Control c in list.Controls.Cast<Control>().ToList()) c.Dispose();
        list.Controls.Clear();
        var members = state.Members;
        if (members.Count == 0) list.Controls.Add(Caption("아직 연결된 기기가 없습니다.", Theme.Body, Theme.Muted));
        foreach (var (id, member) in members)
        {
            var row = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Theme.Pad(0, 4, 0, 4), BackColor = Theme.Surface };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Theme.Scale(40)));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var icon = new Label { Text = member.Platform == "windows" ? Theme.IconLaptop : Theme.IconPhone, Font = Theme.BigIcons, AutoSize = true, ForeColor = Theme.Accent, Anchor = AnchorStyles.Left };
            var name = new Label { Text = $"{member.Name}\n{(member.Platform == "windows" ? "Windows" : "Android")} · 마지막 활동 {Theme.Ago(member.LastSeen)}", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Anchor = AnchorStyles.Left, Margin = Theme.Pad(4, 0, 24, 0) };
            var remove = FlatButton.Danger("삭제");
            remove.Anchor = AnchorStyles.Left;
            string target = id;
            string label = member.Name;
            remove.Click += async (_, _) =>
            {
                if (MessageBox.Show(FindForm(), $"‘{label}’을(를) 그룹에서 삭제할까요?\n남은 기기들은 새 암호 키로 자동 전환되고, 삭제된 기기는 더 이상 내용을 받을 수 없습니다.", "기기 삭제", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
                try { await shell.Sync.Remove(target, default); } catch (Exception e) { shell.ShowError("기기를 삭제하지 못했습니다", e); }
            };
            row.Controls.Add(icon, 0, 0);
            row.Controls.Add(name, 1, 0);
            row.Controls.Add(remove, 2, 0);
            list.Controls.Add(row);
        }
        list.ResumeLayout();
    }

    static Control Toggle(string title, string description, bool value, Action<bool> changed)
    {
        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Theme.Pad(0, 6, 0, 6), BackColor = Theme.Surface };
        var box = new CheckBox { Text = title, Checked = value, AutoSize = true, Font = Theme.Bold, ForeColor = Theme.Text, Margin = Theme.Pad(0) };
        box.CheckedChanged += (_, _) => changed(box.Checked);
        panel.Controls.Add(box);
        panel.Controls.Add(new Label { Text = description, AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, MaximumSize = Theme.Dim(640, 0), Margin = Theme.Pad(20, 0, 0, 0) });
        return panel;
    }
}

/// <summary>Simple one-line input dialog.</summary>
static class Prompt
{
    public static string? Show(IWin32Window owner, string title, string message, string value)
    {
        using var form = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Font = Theme.Body, Padding = Theme.Pad(16) };
        Theme.Style(form);
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        var box = new TextBox { Text = value, Width = Theme.Scale(320), MaxLength = 40, BackColor = Theme.Background, ForeColor = Theme.Text };
        var ok = new FlatButton("확인", primary: true) { DialogResult = DialogResult.OK };
        var cancel = new FlatButton("취소") { DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Width = Theme.Scale(320), Margin = Theme.Pad(0, 12, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        layout.Controls.Add(new Label { Text = message, AutoSize = true, MaximumSize = Theme.Dim(320, 0), Margin = Theme.Pad(0, 0, 0, 8) });
        layout.Controls.Add(box);
        layout.Controls.Add(buttons);
        form.Controls.Add(layout);
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        return form.ShowDialog(owner) == DialogResult.OK && box.Text.Trim().Length > 0 ? box.Text.Trim() : null;
    }
}
