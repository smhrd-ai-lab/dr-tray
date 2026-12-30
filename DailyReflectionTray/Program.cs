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
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, _) => ReportFailure();
        try { Run(); }
        catch (Exception) { ReportFailure(); }
    }

    private static void ReportFailure() => MessageBox.Show(
        "작업을 완료하지 못했습니다. 실행 파일과 Windows 사용자 권한을 확인하고 앱을 다시 시작해 주세요.",
        "데일리 리플렉션", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private static void Run()
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var single = new Mutex(true, @"Global\DailyReflectionTray-" + identity.User!.Value, out var first);
        if (!first) return;
        ApplicationConfiguration.Initialize();
        using var tray = new Tray();
        Application.Run(tray);
    }
}

internal sealed class Tray : ApplicationContext
{
    private readonly NotifyIcon icon;
    private readonly ContextMenuStrip menu = new();
    private readonly Storage store = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DailyReflectionTray"));
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private readonly Library library = new(Path.Combine(Bundle.Root, "assets", "audio"));
    private readonly Chrome chrome = new();
    private readonly Player player = new();
    private AccountDialog? account;
    private PreviewDialog? preview;
    private AboutDialog? about;
    private readonly Alerts alerts;
    private string last = "";
    private bool opening, closing, blocked;
    private DateTime? scheduledOpenUntil;
    private int accountVersion;

    internal Tray()
    {
        alerts = new Alerts(library, player.Start, player.StopAnnouncement, OpenForSession);
        menu.Items.Add("지금 열기", null, (_, _) => _ = Open());
        menu.Items.Add("테스트 작동", null, (_, _) =>
        {
            if (opening)
            {
                Info("Chrome을 여는 중입니다. 완료 후 다시 시도해 주세요.");
                return;
            }
            alerts.Test(Schedule.Now);
        });
        menu.Items.Add("계정 관리…", null, (_, _) => Edit());
        menu.Items.Add("음성 미리 듣기…", null, (_, _) =>
        {
            if (preview is null || preview.IsDisposed) preview = new(library, player);
            preview.Show();
            preview.Activate();
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("다음 알림 확인", null, (_, _) =>
        {
            var next = Schedule.Next(Schedule.Now);
            var date = next.Start.ToString("M월 d일 dddd HH:mm", new System.Globalization.CultureInfo("ko-KR"));
            Info($"{date}  ·  {next.Period} (한국 시간)");
        });
        var startup = new ToolStripMenuItem("Windows 시작 시 실행");
        startup.Click += (_, _) =>
        {
            try { startup.Checked = store.SetAutoStart(!startup.Checked); }
            catch { Info("자동 실행 설정을 변경하지 못했습니다."); }
        };
        menu.Items.Add(startup);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(CreateManualItem(Process.Start, Info));
        menu.Items.Add($"프로그램 정보  ·  {AppInfo.Version}", null, (_, _) =>
        {
            if (about is null || about.IsDisposed) about = new AboutDialog();
            about.Show();
            about.Activate();
        });
        menu.Items.Add("프로그램 종료", null, (_, _) =>
        {
            if ((chrome.HasWindows || opening) && MessageBox.Show(
                "앱으로 연 Chrome 창이 닫힐 수 있습니다. 프로그램을 종료할까요?",
                "데일리 리플렉션", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            closing = true;
            ExitThread();
        });
        icon = new NotifyIcon
        {
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            Text = AppInfo.DisplayName, Visible = true, ContextMenuStrip = menu
        };
        try { startup.Checked = store.InitializeAutoStart(); }
        catch { Info("Windows 자동 실행을 설정하지 못했습니다. 트레이 메뉴에서 다시 시도해 주세요."); }
        icon.DoubleClick += (_, _) => _ = Open();
        try { last = store.Last; } catch { Info("이전 알림 기록을 읽지 못했습니다."); }
        timer.Tick += (_, _) => Check(Schedule.Now);
        timer.Start();
        Application.Idle += FirstRun;
    }

    private void FirstRun(object? sender, EventArgs e)
    {
        Application.Idle -= FirstRun;
        Check(Schedule.Now);
        if (!store.HasAccount && alerts.Current is null) Edit();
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

    private void Edit()
    {
        if (account is null || account.IsDisposed)
            account = new(store, () => { accountVersion++; blocked = false; });
        account.Show();
        account.Activate();
    }

    private void Check(DateTime now)
    {
        alerts.Refresh(now);
        if (Schedule.Due(now, last) is not Session session) return;
        last = session.Key;
        try { store.Mark(session); } catch { Info("알림 기록을 저장하지 못했습니다. 재실행 시 중복될 수 있습니다."); }
        alerts.Start(session, now);
    }

    private void OpenForSession(DateTime end)
    {
        if (opening) scheduledOpenUntil = end;
        else _ = Open();
    }

    private async Task Open()
    {
        if (opening || closing) return;
        if (blocked) { Edit(); return; }
        Account? saved;
        try { saved = store.Read(); }
        catch { Info("계정 정보를 다시 등록해 주세요."); Edit(); return; }
        if (saved == null) { Edit(); return; }
        opening = true;
        var version = accountVersion;
        try
        {
            await chrome.Open(saved, () =>
            {
                if (version != accountVersion) return;
                blocked = true;
                try { store.Delete(); } catch { Info("기존 계정을 직접 삭제해 주세요."); }
                Info("Chrome에서 비밀번호를 변경한 뒤 계정을 다시 등록해 주세요.");
            });
        }
        catch (LoginIssue error) { Info(error.Message); }
        catch (System.Text.Json.JsonException) { Info("사이트 응답의 형식을 확인할 수 없습니다."); }
        catch { Info("Chrome 또는 사이트 연결을 확인한 뒤 ‘지금 열기’로 다시 시도해 주세요."); }
        finally
        {
            opening = false;
            var until = scheduledOpenUntil;
            scheduledOpenUntil = null;
            if (!closing && until is DateTime end && Schedule.Now < end) _ = Open();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closing = true;
            timer.Dispose();
            alerts.Dispose();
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
