namespace DailyReflectionTray;

internal static class Theme
{
    internal static readonly Color Blue = Color.FromArgb(13, 92, 230);
    internal static readonly Color Navy = Color.FromArgb(23, 40, 65);
    internal static readonly Color Muted = Color.FromArgb(75, 95, 121);

    internal static Button Button(string text, bool primary = true)
    {
        var b = new Button
        {
            Text = text, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            BackColor = primary ? Blue : Color.FromArgb(235, 241, 250),
            ForeColor = primary ? Color.White : Navy,
            Font = new Font("맑은 고딕", 10, FontStyle.Bold)
        };
        b.FlatAppearance.BorderSize = 0;
        return b;
    }
}

internal sealed class Notice : Form
{
    private readonly Session session;
    private readonly Button dismiss = Theme.Button("확인");
    private readonly Image? logo;
    private readonly bool late;
    private readonly bool isTest;
    private int remaining;
    internal void RefreshRemaining(DateTime now)
    {
        if (!late) return;
        int minutes = (int)Math.Ceiling((Until - now).TotalMinutes);
        if (remaining == minutes) return;
        remaining = minutes;
        Invalidate();
    }
    internal DateTime Until => session.End;

    internal Notice(Session session, DateTime now, bool isTest = false)
    {
        this.session = session;
        this.isTest = isTest;
        late = !session.OnTime(now);
        RefreshRemaining(now);
        Text = isTest ? "데일리 리플렉션 · 테스트 작동" : "데일리 리플렉션";
        if (isTest) dismiss.Text = "테스트 닫기";
        DoubleBuffered = true;
        ResizeRedraw = true;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Color.White;
        var path = Path.Combine(Bundle.Root, "assets", "daily-reflection-logo.png");
        try { logo = Image.FromFile(path); } catch { logo = null; }
        dismiss.Click += (_, _) => Close();
        Controls.Add(dismiss);
        AcceptButton = CancelButton = dismiss;
        Bounds = Displays.Notice(Displays.Primary);
        Shown += (_, _) => { Bounds = Displays.Notice(Displays.Primary); Activate(); };
        FormClosed += (_, _) => logo?.Dispose();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        int w = ClientSize.Width, h = ClientSize.Height;
        dismiss.SetBounds(w * 38 / 100, h * 78 / 100, w * 24 / 100, h * 12 / 100);
        dismiss.Font = new Font("맑은 고딕", Math.Max(12, Math.Min(w / 35f, h / 23f)), FontStyle.Bold, GraphicsUnit.Pixel);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        int w = ClientSize.Width, h = ClientSize.Height;
        float unit = Math.Min(w / 1.7f, h);
        using var accent = new SolidBrush(Theme.Blue);
        g.FillRectangle(accent, 0, 0, w, Math.Max(4, h / 95));
        using var edge = new Pen(Color.FromArgb(179, 200, 235), 2);
        g.DrawRectangle(edge, 0, 0, w - 1, h - 1);
        void Line(string text, float y, float size, Color color, bool bold = true)
        {
            using var font = new Font("맑은 고딕", unit * size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            TextRenderer.DrawText(g, text, font, new Rectangle(0, (int)((y - size) * h), w, (int)(2 * size * h)),
                color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
        if (logo != null)
        {
            int lw = (int)(unit * .49f), lh = lw * logo.Height / logo.Width;
            g.DrawImage(logo, (w - lw) / 2, (int)(h * .145) - lh / 2, lw, lh);
        }
        else Line(Text, .145f, .054f, Theme.Blue);
        Line(isTest ? $"테스트 작동  ·  {session.Period}" : session.Period, .31f, .048f, Theme.Blue);
        Line(late ? "회고가 진행 중입니다" : "회고를 시작합니다", .465f, .122f, Theme.Navy);
        Line(late ? $"{session.End:HH:mm}까지   ·   {remaining}분 남음" : $"{session.Start:HH:mm}  –  {session.End:HH:mm}",
            .64f, late ? .065f : .081f, Theme.Muted, false);
    }
}

internal class Dialog : Form
{
    protected Dialog(string title, int height, int titleWidth = 432)
    {
        Font = new Font("맑은 고딕", 10);
        ForeColor = Theme.Navy;
        BackColor = Color.White;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        Text = title;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        ClientSize = new Size(480, height);
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        Place(new Label { Text = title, Font = new Font(Font.FontFamily, 16, FontStyle.Bold) }, 24, 19, titleWidth, 38);
    }

    protected T Place<T>(T control, int x, int y, int w, int h) where T : Control
    {
        control.SetBounds(x, y, w, h);
        Controls.Add(control);
        return control;
    }
}

internal sealed class AboutDialog : Dialog
{
    internal AboutDialog() : base(AppInfo.Product, 352, 332)
    {
        Text = $"프로그램 정보 · {AppInfo.Version}";
        Place(new Label
        {
            Text = AppInfo.Version, Font = new Font(Font, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter, BackColor = Color.FromArgb(235, 242, 255),
            ForeColor = Theme.Blue
        }, 368, 20, 88, 31);
        Place(new Label { Text = AppInfo.Description.Replace(". ", ".\n"), ForeColor = Theme.Muted }, 24, 68, 432, 55);
        Place(new Panel { BackColor = Color.FromArgb(224, 231, 241) }, 24, 133, 432, 1);
        void Row(int y, string name, string text)
        {
            Place(new Label { Text = name, Font = new Font(Font, FontStyle.Bold) }, 24, y, 116, 26);
            Place(new Label { Text = text }, 145, y, 311, 26);
        }
        Row(151, "지금 열기", "알림 없이 회고 사이트를 엽니다.");
        Row(183, "테스트 작동", "시작 알림과 Chrome 자동 로그인을 실행합니다.");
        Row(215, "계정 관리", "로그인할 강사 계정을 등록하거나 삭제합니다.");
        Row(247, "음성 미리 듣기", "차임벨과 안내 음성을 확인합니다.");
        Place(new Label { Text = AppInfo.Copyright, ForeColor = Theme.Muted }, 24, 303, 306, 28);
        var close = Place(Theme.Button("닫기"), 346, 292, 110, 40);
        close.Click += (_, _) => Close();
        AcceptButton = CancelButton = close;
    }
}

internal sealed class PreviewDialog : Dialog
{
    internal PreviewDialog(Library library, Player player) : base("음성 미리 듣기", 514)
    {
        Place(new Label { Text = "목록에서 더블클릭하면 해당 음성만 재생됩니다.", ForeColor = Theme.Muted }, 24, 64, 440, 28);
        var list = Place(new ListBox { IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle,
            Font = new Font(Font.FontFamily, 12), ForeColor = Theme.Navy }, 24, 102, 432, 298);
        list.Items.AddRange(library.Preview());
        var state = Place(new Label { Text = "예약 음성은 매번 무작위로 정해집니다.", ForeColor = Theme.Muted }, 24, 412, 432, 26);
        var stop = Place(Theme.Button("정지", false), 196, 450, 110, 40);
        var play = Place(Theme.Button("미리 듣기"), 316, 450, 140, 40);
        void Listen(object? sender, EventArgs e)
        {
            if (list.SelectedItem is Clip clip) player.Preview(clip);
            else state.Text = "먼저 들어볼 항목을 클릭해 주세요.";
        }
        void UpdateStatus(string text) => state.Text = text;
        play.Click += Listen;
        list.DoubleClick += Listen;
        stop.Click += (_, _) => player.StopPreview();
        AcceptButton = play;
        player.Status += UpdateStatus;
        FormClosed += (_, _) => { player.Status -= UpdateStatus; player.StopPreview(); };
    }
}

internal sealed class AccountDialog : Dialog
{
    internal AccountDialog(Storage store, Action updated) : base("강사 계정 관리", 352)
    {
        Place(new Label { Text = "공용 Windows 계정에서는 다음 사용자가 이 계정으로 로그인할 수 있습니다. 수업 후 계정을 삭제해 주세요.", ForeColor = Theme.Muted }, 24, 66, 432, 55);
        Place(new Label { Text = "아이디" }, 24, 139, 88, 28);
        Place(new Label { Text = "비밀번호" }, 24, 187, 88, 28);
        var id = Place(new TextBox { MaxLength = 100 }, 118, 136, 338, 30);
        var password = Place(new TextBox { MaxLength = 1024, UseSystemPasswordChar = true }, 118, 184, 338, 30);
        var status = Place(new Label { ForeColor = Color.Firebrick }, 24, 228, 432, 46);
        try { id.Text = store.Read()?.Id ?? ""; }
        catch { status.Text = "저장된 정보를 읽을 수 없습니다. 다시 등록해 주세요."; }
        var remove = Place(Theme.Button("계정 삭제", false), 24, 288, 114, 40);
        remove.Enabled = store.HasAccount;
        var save = Place(Theme.Button("저장"), 336, 288, 120, 40);
        AcceptButton = save;
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(id.Text) || password.Text.Length == 0)
            { status.Text = "아이디와 비밀번호를 모두 입력해 주세요."; return; }
            try { store.Save(new(id.Text, password.Text)); }
            catch { status.Text = "계정을 암호화해 저장하지 못했습니다."; return; }
            updated();
            Close();
        };
        remove.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "저장된 계정을 삭제할까요? 이미 열린 Chrome 창은 직접 닫아 주세요.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try { store.Delete(); }
            catch { status.Text = "계정 삭제에 실패했습니다."; return; }
            updated();
            Close();
        };
        FormClosed += (_, _) => password.Clear();
    }
}
