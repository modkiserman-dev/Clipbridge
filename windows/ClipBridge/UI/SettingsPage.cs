using System.Diagnostics;

namespace ClipBridge;

class SettingsPage : Page
{
    readonly MainForm shell;
    readonly Label versionLabel;
    readonly TextBox server = new() { Width = 320 };

    public SettingsPage(MainForm shell) : base("설정")
    {
        this.shell = shell;
        var s = shell.Settings;

        var (general, generalBody) = NewCard("일반");
        generalBody.Controls.Add(Toggle("Windows를 시작할 때 자동 실행", "작업 표시줄 아이콘으로 조용히 시작합니다.", AppSettings.StartWithWindows, v =>
        {
            try { AppSettings.StartWithWindows = v; } catch (Exception e) { shell.ShowError("자동 실행을 설정하지 못했습니다", e); }
        }));
        generalBody.Controls.Add(Toggle("창을 닫아도 작업 표시줄에서 계속 실행", "끄면 오른쪽 위 X를 눌렀을 때 프로그램이 완전히 종료되어 더 이상 받지 않습니다.", s.CloseToTray, v => { s.CloseToTray = v; s.Save(); }));
        generalBody.Controls.Add(Toggle("받았을 때 알림 표시", "다른 기기에서 보낸 항목이 도착하면 화면 오른쪽 아래에 알려 줍니다.", s.ShowNotifications, v => { s.ShowNotifications = v; s.Save(); }));
        Column.Controls.Add(general);

        var (clip, clipBody) = NewCard("클립보드");
        clipBody.Controls.Add(Toggle("클립보드 기록 저장", $"텍스트와 이미지를 각각 최근 {History.MaxPerKind}개까지 이 PC에 보관합니다.", s.SaveHistory, v => { s.SaveHistory = v; s.Save(); }));
        Column.Controls.Add(clip);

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
        advancedBody.Controls.Add(Caption("중계 서버(ntfy) 주소입니다. 내용은 기기에서 암호화되므로 서버는 내용을 볼 수 없습니다. 바꾸면 이 기기는 그룹에서 빠지고, 다른 기기들도 같은 서버 주소를 입력한 뒤 다시 연결해야 합니다.", Theme.Body, Theme.Muted));
        server.Text = shell.Sync.State.Group.Server;
        var apply = new FlatButton("적용");
        apply.Click += async (_, _) =>
        {
            string value;
            try { value = Group.CheckServer(server.Text); }
            catch (Exception e) { shell.ShowError("서버 주소가 올바르지 않습니다", e); return; }
            if (value == shell.Sync.State.Group.Server) return;
            if (MessageBox.Show(FindForm(), "서버를 바꾸면 이 기기는 현재 그룹에서 빠집니다. 계속할까요?", "서버 변경", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            try { await shell.Sync.ChangeServer(value, default); } catch (Exception e) { shell.ShowError("서버를 바꾸지 못했습니다", e); }
        };
        var reset = new FlatButton("기본값");
        reset.Click += (_, _) => server.Text = Group.DefaultServer;
        advancedBody.Controls.Add(Row(server, apply, reset));
        var folder = new FlatButton("데이터 폴더 열기");
        folder.Click += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.Root}\"") { UseShellExecute = true });
        advancedBody.Controls.Add(Row(folder));
        Column.Controls.Add(advanced);

        var (about, aboutBody) = NewCard("정보");
        aboutBody.Controls.Add(Caption("ClipBridge는 PC, 폰, 태블릿 사이에서 클립보드를 주고받는 오픈소스 앱입니다. 전송 내용은 그룹 키로 종단간 암호화됩니다.", Theme.Body, Theme.Muted));
        var source = new LinkLabel { Text = "github.com/" + Updater.Repository, AutoSize = true, LinkColor = Theme.Accent };
        source.LinkClicked += (_, _) => MainForm.OpenUrl("https://github.com/" + Updater.Repository);
        aboutBody.Controls.Add(source);
        Column.Controls.Add(about);
    }

    static Control Toggle(string title, string description, bool value, Action<bool> changed)
    {
        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0, 6, 0, 6), BackColor = Theme.Surface };
        var box = new CheckBox { Text = title, Checked = value, AutoSize = true, Font = Theme.Bold, Margin = new Padding(0) };
        box.CheckedChanged += (_, _) => changed(box.Checked);
        panel.Controls.Add(box);
        panel.Controls.Add(new Label { Text = description, AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, MaximumSize = new Size(640, 0), Margin = new Padding(20, 0, 0, 0) });
        return panel;
    }
}
