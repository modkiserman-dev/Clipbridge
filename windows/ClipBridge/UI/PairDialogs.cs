namespace ClipBridge;

/// <summary>Shows a short code for another device to type, then asks the user to approve the request.</summary>
class AddDeviceDialog : Form
{
    readonly MainForm shell;
    readonly Label code = new() { AutoSize = true, Font = new Font("Consolas", 40f, FontStyle.Bold), ForeColor = Theme.Accent, Margin = new Padding(0, 8, 0, 4) };
    readonly Label remaining = new() { AutoSize = true, ForeColor = Theme.Muted };
    readonly Label info = new() { AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(0, 10, 0, 0), ForeColor = Theme.Text };
    readonly Panel requestPanel = new() { AutoSize = true, Visible = false, Margin = new Padding(0, 14, 0, 0), BackColor = Theme.AccentSoft, Padding = new Padding(14) };
    readonly Label requestText = new() { AutoSize = true, MaximumSize = new Size(410, 0), ForeColor = Theme.Text };
    readonly Label sasLabel = new() { AutoSize = true, Font = new Font("Consolas", 28f, FontStyle.Bold), ForeColor = Theme.Text, Margin = new Padding(0, 6, 0, 6) };
    readonly FlatButton allow = new("허용", primary: true);
    readonly FlatButton deny = new("거부");
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    readonly Queue<JoinRequest> pending = new();
    PairInvite? invite;
    JoinRequest? current;
    /// <summary>Devices approved here but not yet heard from in the group, with their last-seen time at approval.</summary>
    readonly Dictionary<string, (string Name, long? SeenBefore)> waiting = new();
    readonly System.Windows.Forms.Timer waitTimer = new() { Interval = 60_000 };

    public AddDeviceDialog(MainForm shell)
    {
        this.shell = shell;
        Text = "기기 추가";
        Icon = Theme.AppIcon();
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Theme.Style(this);
        Font = Theme.Body;
        Padding = new Padding(24);

        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { Text = "연결할 기기에서 이 코드를 입력하세요", Font = Theme.Subtitle, AutoSize = true });
        layout.Controls.Add(new Label { Text = "폰·태블릿: ClipBridge 앱 → 홈 또는 설정 → 코드 입력\nPC: ClipBridge → 설정 → 다른 기기의 코드 입력", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 6, 0, 0) });
        code.Text = "····";
        layout.Controls.Add(code);
        layout.Controls.Add(remaining);
        layout.Controls.Add(info);

        var requestLayout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.AccentSoft };
        requestLayout.Controls.Add(requestText);
        requestLayout.Controls.Add(sasLabel);
        var buttons = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.AccentSoft };
        buttons.Controls.Add(allow);
        buttons.Controls.Add(deny);
        requestLayout.Controls.Add(buttons);
        requestPanel.Controls.Add(requestLayout);
        layout.Controls.Add(requestPanel);

        var close = new FlatButton("닫기") { Margin = new Padding(0, 18, 0, 0) };
        close.Click += (_, _) => Close();
        layout.Controls.Add(close);
        Controls.Add(layout);
        CancelButton = close;

        allow.Click += async (_, _) => await Answer(true);
        deny.Click += async (_, _) => await Answer(false);
        timer.Tick += (_, _) => Tick();
        waitTimer.Tick += (_, _) =>
        {
            waitTimer.Stop();
            if (waiting.Count == 0) return;
            info.Text = $"‘{string.Join("’, ‘", waiting.Values.Select(w => w.Name))}’이(가) 아직 연결을 마치지 못했습니다. 상대 기기 화면을 확인하고, 실패했다고 나오면 그 기기에서 코드를 다시 입력해 주세요.";
        };
    }

    /// <summary>Confirms an approved device once it has actually said hello in the group.</summary>
    void CheckJoined()
    {
        if (IsDisposed || waiting.Count == 0) return;
        var members = shell.Sync.State.Members.ToDictionary(m => m.Key, m => m.Value);
        foreach (var (id, w) in waiting.ToList())
        {
            if (!members.TryGetValue(id, out var m) || m.LastSeen == w.SeenBefore) continue;
            waiting.Remove(id);
            info.Text = $"‘{m.Name}’을(를) 연결했습니다. 다른 기기도 같은 코드로 추가할 수 있습니다.";
        }
        if (waiting.Count == 0) waitTimer.Stop();
    }

    void OnStateChanged() => shell.OnUi(CheckJoined);

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        invite = shell.Sync.Invite();
        invite.Requested += r => shell.OnUi(() => { pending.Enqueue(r); if (current == null) Next(); });
        invite.Failed += m => shell.OnUi(() => info.Text = "중계 서버 연결이 불안정합니다: " + m);
        invite.Start();
        shell.Sync.State.Changed += OnStateChanged;
        code.Text = PairCode.Display(invite.Code);
        info.Text = "코드는 10분 동안 유효합니다. 상대 기기가 코드를 입력하면 여기에서 허용 여부를 묻습니다.";
        Tick();
        timer.Start();
    }

    void Tick()
    {
        if (invite == null) return;
        var left = invite.Expires - DateTime.UtcNow;
        if (left <= TimeSpan.Zero)
        {
            remaining.Text = "코드가 만료되었습니다. 창을 닫고 다시 ‘기기 추가’를 눌러 주세요.";
            code.ForeColor = Theme.Muted;
            timer.Stop();
            return;
        }
        remaining.Text = $"{(int)left.TotalMinutes}:{left.Seconds:D2} 남음";
    }

    void Next()
    {
        current = pending.Count > 0 ? pending.Dequeue() : null;
        requestPanel.Visible = current != null;
        if (current == null) return;
        string platform = current.Platform == "windows" ? "Windows PC" : "Android";
        requestText.Text = $"‘{current.Name}’({platform})이(가) 연결을 요청했습니다.\n상대 기기 화면에 아래 숫자가 똑같이 보이면 허용을 누르세요.";
        sasLabel.Text = current.Sas;
        allow.Enabled = deny.Enabled = true;
        Activate();
    }

    async Task Answer(bool approve)
    {
        if (invite == null || current == null) return;
        allow.Enabled = deny.Enabled = false;
        var request = current;
        try
        {
            long? seenBefore = shell.Sync.State.Members.Where(m => m.Key == request.DeviceId).Select(m => (long?)m.Value.LastSeen).FirstOrDefault();
            if (approve) await invite.Approve(request, default);
            else await invite.Reject(request, default);
            if (approve)
            {
                // Sending the approval is not the end: the other device still has to receive it and join.
                waiting[request.DeviceId] = (request.Name, seenBefore);
                info.Text = $"허용했습니다. ‘{request.Name}’이(가) 연결을 마치기를 기다리는 중…";
                waitTimer.Stop();
                waitTimer.Start();
                CheckJoined();
            }
            else info.Text = "요청을 거부했습니다.";
        }
        catch (Exception e) { info.Text = "응답을 보내지 못했습니다: " + e.Message; allow.Enabled = deny.Enabled = true; return; }
        Next();
    }

    protected override async void OnFormClosed(FormClosedEventArgs e)
    {
        timer.Stop();
        timer.Dispose();
        waitTimer.Stop();
        waitTimer.Dispose();
        shell.Sync.State.Changed -= OnStateChanged;
        base.OnFormClosed(e);
        if (invite != null) await invite.DisposeAsync();
    }
}

/// <summary>Joins another device's group by typing the code shown there.</summary>
class JoinDialog : Form
{
    readonly MainForm shell;
    readonly TextBox codeBox = new() { Font = new Font("Consolas", 24f, FontStyle.Bold), Width = 160, MaxLength = 6, CharacterCasing = CharacterCasing.Upper, TextAlign = HorizontalAlignment.Center, BackColor = Theme.Background, ForeColor = Theme.Text };
    readonly TextBox serverBox = new() { Width = 300, BackColor = Theme.Background, ForeColor = Theme.Text };
    readonly Label message = new() { AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 12, 0, 0), ForeColor = Theme.Text };
    readonly Label sas = new() { AutoSize = true, Font = new Font("Consolas", 28f, FontStyle.Bold), Visible = false, ForeColor = Theme.Text };
    readonly FlatButton connect = new("연결", primary: true);
    readonly CancellationTokenSource cancel = new();

    public JoinDialog(MainForm shell)
    {
        this.shell = shell;
        Text = "다른 기기의 코드 입력";
        Icon = Theme.AppIcon();
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Theme.Style(this);
        Font = Theme.Body;
        Padding = new Padding(24);

        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { Text = "상대 기기의 ‘기기 추가’ 화면에 보이는 4자리 코드", Font = Theme.Subtitle, AutoSize = true });
        layout.Controls.Add(new Label { Text = "연결하면 이 PC는 상대 기기의 그룹으로 옮겨 갑니다.", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 4, 0, 10) });
        layout.Controls.Add(codeBox);
        var advanced = new LinkLabel { Text = "고급: 중계 서버 주소", AutoSize = true, Margin = new Padding(0, 12, 0, 0), LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent };
        serverBox.Text = Group.DefaultServer;
        serverBox.Visible = false;
        advanced.LinkClicked += (_, _) => serverBox.Visible = !serverBox.Visible;
        layout.Controls.Add(advanced);
        layout.Controls.Add(serverBox);
        layout.Controls.Add(message);
        layout.Controls.Add(sas);
        var close = new FlatButton("닫기");
        close.Click += (_, _) => Close();
        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 16, 0, 0) };
        buttons.Controls.Add(connect);
        buttons.Controls.Add(close);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AcceptButton = connect;
        CancelButton = close;
        connect.Click += async (_, _) => await Connect();
    }

    async Task Connect()
    {
        if (PairCode.Normalize(codeBox.Text) == null) { message.Text = "코드는 4자리 영문·숫자입니다."; return; }
        connect.Enabled = false;
        codeBox.Enabled = false;
        message.Text = "상대 기기를 찾는 중…";
        try
        {
            await shell.Sync.Join(serverBox.Text, codeBox.Text, number => shell.OnUi(() =>
            {
                sas.Text = number;
                sas.Visible = true;
                message.Text = "상대 기기에 아래 숫자가 똑같이 보이는지 확인한 뒤, 상대 기기에서 ‘허용’을 눌러 주세요.";
            }), cancel.Token);
            sas.Visible = false;
            message.Text = "연결되었습니다.";
            await Task.Delay(900);
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            sas.Visible = false;
            message.Text = e.Message;
            connect.Enabled = true;
            codeBox.Enabled = true;
        }
        catch { }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        cancel.Cancel();
        base.OnFormClosed(e);
    }
}
