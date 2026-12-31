using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace DailyReflectionTray;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args is ["--verify-bundle"])
        {
            Environment.ExitCode = Bundle.Verify();
            return;
        }
        if (args is ["--update", var pid, var token] && int.TryParse(pid, out int parent) &&
            Guid.TryParseExact(token, "N", out var transaction))
        {
            Environment.ExitCode = UpdateInstaller.Run(parent, transaction);
            return;
        }
        bool restored = args is ["--restored"];
        Guid startup = default;
        if (args.Length > 0 && !restored &&
            !(args is ["--updated", var key] && Guid.TryParseExact(key, "N", out startup))) return;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, _) => ReportFailure();
        try { Run(startup, restored); }
        catch (Exception)
        {
            if (startup == default) ReportFailure();
            Environment.ExitCode = 1;
        }
    }

    private static void ReportFailure() => MessageBox.Show(
        "작업을 완료하지 못했습니다. 실행 파일과 Windows 사용자 권한을 확인하고 앱을 다시 시작해 주세요.",
        "데일리 리플렉션", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private static void Run(Guid startup, bool restored)
    {
        if (!restored && startup == default && Mutex.TryOpenExisting(UpdateInstaller.Replacing, out var replacing))
        {
            replacing.Dispose();
            return;
        }
        using var started = startup == default ? null :
            EventWaitHandle.OpenExisting(UpdateInstaller.EventName(startup, "started"));
        using var identity = WindowsIdentity.GetCurrent();
        using var single = new Mutex(true, @"Global\DailyReflectionTray-" + identity.User!.Value, out var first);
        if (!first) return;
        ApplicationConfiguration.Initialize();
        using var tray = new Tray(started, restored);
        tray.Start();
        Application.Run(tray);
    }
}

internal sealed class Tray : ApplicationContext
{
    private readonly NotifyIcon icon;
    private readonly ContextMenuStrip menu = new();
    private readonly ToolStripMenuItem startup = new("Windows 시작 시 실행");
    private readonly ToolStripMenuItem monitorMenu = new("안내 화면 모니터");
    private readonly DisplaySelector displays;
    private DisplayPair layout;
    internal ToolStripItem ExitItem { get; }
    private readonly Storage store = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DailyReflectionTray"));
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private readonly Library library = new(Path.Combine(Bundle.Root, "assets", "audio"));
    private readonly Chrome chrome;
    private readonly Player player = new();
    private readonly LoginFlow login;
    private readonly TrayUpdates updates;
    private readonly EventWaitHandle? started;
    private readonly bool restored;
    private PreviewDialog? preview;
    private AboutDialog? about;
    private readonly Alerts alerts;
    private string last = "";
    private bool closing;
    private bool disposed;

    internal Tray(EventWaitHandle? started = null, bool restored = false)
    {
        this.started = started;
        this.restored = restored;
        displays = new DisplaySelector(store, Displays.Connected, Info);
        chrome = new Chrome(() => displays.Current.Chrome.Area);
        login = new LoginFlow(store, chrome.Open);
        alerts = new Alerts(library, player.Start, player.StopAnnouncement, _ => login.Open(),
            () => displays.Current.Notice.Area);
        updates = new TrayUpdates(CanRestart, Quit, Info);
        menu.Items.Add("지금 열기", null, (_, _) => _ = login.Open());
        menu.Items.Add("테스트 작동", null, (_, _) =>
        {
            if (login.Opening)
            {
                Info("Chrome을 여는 중입니다. 완료 후 다시 시도해 주세요.");
                return;
            }
            alerts.Test(Schedule.Now);
        });
        menu.Items.Add("계정 관리…", null, (_, _) =>
        {
            if (login.Opening) Info("로그인 중입니다. 잠시 후 다시 시도해 주세요.");
            else login.Edit();
        });
        menu.Items.Add("음성 미리 듣기…", null, (_, _) =>
        {
            if (preview is null || preview.IsDisposed) preview = new(library, player);
            preview.Show();
            preview.Activate();
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(monitorMenu);
        menu.Opening += (_, _) => displays.Populate(monitorMenu, () => RefreshDisplays(force: true));
        menu.Items.Add("다음 알림 확인", null, (_, _) =>
        {
            var next = Schedule.Next(Schedule.Now);
            var date = next.Start.ToString("M월 d일 dddd HH:mm", new System.Globalization.CultureInfo("ko-KR"));
            Info($"{date}  ·  {next.Period} (한국 시간)");
        });
        startup.Click += (_, _) =>
        {
            try { startup.Checked = store.SetAutoStart(!startup.Checked); }
            catch { Info("자동 실행 설정을 변경하지 못했습니다."); }
        };
        menu.Items.Add(startup);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(CreateManualItem(Process.Start, Info));
        menu.Items.Add("업데이트 확인", null, (_, _) => updates.Manual());
        menu.Items.Add($"프로그램 정보  ·  {AppInfo.Version}", null, (_, _) =>
        {
            if (about is null || about.IsDisposed) about = new AboutDialog();
            about.Show();
            about.Activate();
        });
        ExitItem = menu.Items.Add("프로그램 종료", null, (_, _) =>
        {
            if ((chrome.HasWindows || login.Opening) && MessageBox.Show(
                "앱으로 연 Chrome 창이 닫힐 수 있습니다. 프로그램을 종료할까요?",
                "데일리 리플렉션", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            Quit();
        });
        icon = new NotifyIcon
        {
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            Text = AppInfo.DisplayName, ContextMenuStrip = menu
        };
    }

    internal void Start()
    {
        icon.Visible = true;
        displays.Load();
        layout = displays.Current;
        try { startup.Checked = store.InitializeAutoStart(); }
        catch { Info("Windows 자동 실행을 설정하지 못했습니다. 트레이 메뉴에서 다시 시도해 주세요."); }
        icon.DoubleClick += (_, _) => _ = login.Open();
        try { last = store.Last; } catch { Info("이전 알림 기록을 읽지 못했습니다."); }
        timer.Tick += (_, _) =>
        {
            if (alerts.Current != null || chrome.HasWindows) RefreshDisplays();
            Check(Schedule.Now);
            if (!closing) updates.Tick();
        };
        timer.Start();
        Application.Idle += FirstRun;
    }

    private async void RefreshDisplays(bool force = false)
    {
        if (closing) return;
        var next = displays.Current;
        if (!force && next == layout) return;
        layout = next;
        alerts.Current?.PlaceOn(next.Notice.Area);
        if (!await chrome.Reposition())
            Info("열려 있는 Chrome 현황 창을 옮기지 못했습니다. 모니터 연결을 확인해 주세요.");
    }

    private void FirstRun(object? sender, EventArgs e)
    {
        Application.Idle -= FirstRun;
        // Only report a healthy startup once WinForms has entered its message loop.
        started?.Set();
        if (restored) Info("새 버전을 실행하지 못해 이전 버전으로 복구했습니다. 업데이트 확인에서 다시 시도할 수 있습니다.");
        Check(Schedule.Now);
        login.Initialize();
    }

    private bool CanRestart() => !closing && !menu.Visible && alerts.Current == null &&
        !chrome.HasWindows && !login.Opening && login.Current == null &&
        preview is not { IsDisposed: false } && about is not { IsDisposed: false };

    internal void Quit()
    {
        if (closing) return;
        closing = true;
        ExitThread();
    }

    private void Info(string message)
    {
        if (!closing) icon.ShowBalloonTip(5500, "데일리 리플렉션", message, ToolTipIcon.Info);
    }

    internal static ToolStripMenuItem CreateManualItem(Func<ProcessStartInfo, Process?> launch, Action<string> notify)
    {
        const string url = "https://auth.smhrd.or.kr/manual/dr-tray/";
        return new("사용 매뉴얼", null, (_, _) =>
        {
            try { launch(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                notify($"기본 브라우저를 열 수 없습니다. 다음 주소를 직접 열어 주세요.\n{url}");
            }
        });
    }

    private void Check(DateTime now)
    {
        alerts.Refresh(now);
        if (Schedule.Due(now, last) is not Session session) return;
        last = session.Key;
        try { store.Mark(session); } catch { Info("알림 기록을 저장하지 못했습니다. 재실행 시 중복될 수 있습니다."); }
        alerts.Start(session, now);
    }

    protected override void Dispose(bool disposing)
    {
        // WinForms disposes the context when its loop ends. The owner's using also calls Dispose.
        if (disposing && !disposed)
        {
            disposed = true;
            closing = true;
            Application.Idle -= FirstRun;
            timer.Dispose();
            updates.Dispose();
            alerts.Dispose();
            login.Dispose();
            preview?.Dispose();
            about?.Dispose();
            icon.Visible = false;
            icon.Dispose();
            menu.Dispose();
            player.Dispose();
            chrome.Dispose();
        }
        base.Dispose(disposing);
    }
}
