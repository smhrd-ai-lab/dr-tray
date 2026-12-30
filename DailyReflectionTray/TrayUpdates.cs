using System.Net.Http;
using System.Security.Cryptography;

namespace DailyReflectionTray;

internal sealed class TrayUpdates : IDisposable
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly CancellationTokenSource lifetime = new();
    private readonly UpdateFiles files = new(Environment.ProcessPath!);
    private readonly Func<bool> idle;
    private readonly Action exit;
    private readonly Action<string> notify;
    private DateTime nextCheck = DateTime.UtcNow.AddSeconds(Random.Shared.Next(10, 61));
    private DateTime nextApply;
    private bool busy;
    private bool showing;
    private bool warned;
    private ReleaseManifest? pending;
    private bool requested;
    private bool disposed;

    internal TrayUpdates(Func<bool> idle, Action exit, Action<string> notify)
    {
        this.idle = idle;
        this.exit = exit;
        this.notify = notify;
    }

    internal static bool ProtectedTime(DateTime now) =>
        Schedule.Upcoming(now).Any(session => now >= session.Start.AddMinutes(-5) && now < session.End);

    private bool CanRestart() => !lifetime.IsCancellationRequested && !showing && idle() && !ProtectedTime(Schedule.Now);

    internal void Tick()
    {
        if (busy || lifetime.IsCancellationRequested) return;
        if (pending != null)
        {
            if (DateTime.UtcNow >= nextApply && CanRestart()) _ = Apply();
        }
        else if (DateTime.UtcNow >= nextCheck) _ = Check(false);
    }

    internal void Manual()
    {
        if (busy) { Show("업데이트를 확인하거나 준비하고 있습니다."); return; }
        if (pending != null) { Show(PendingText(pending)); return; }
        _ = Check(true);
    }

    private static string PendingText(ReleaseManifest release) =>
        $"v{release.Version} 다운로드를 마쳤습니다.\n회고나 앱 사용이 끝나면 자동으로 업데이트합니다.\n앱으로 연 Chrome 창은 사용 후 직접 닫아 주세요.";

    private void Show(string text)
    {
        if (showing) return;
        showing = true;
        try { MessageBox.Show(text, "데일리 리플렉션 · 업데이트 확인", MessageBoxButtons.OK, MessageBoxIcon.Information); }
        finally { showing = false; }
    }

    private async Task Check(bool manual)
    {
        busy = true;
        requested = manual;
        try
        {
            var cancel = lifetime.Token;
            pending = await Task.Run(async () =>
            {
                files.CleanWorker();
                return await new UpdateFeed(Client, files).Check(manual, cancel);
            }, cancel);
            nextCheck = DateTime.UtcNow.AddHours(3);
            nextApply = DateTime.MinValue;
            if (manual && !cancel.IsCancellationRequested)
                Show(pending == null ? $"{AppInfo.Version} 최신 버전을 사용하고 있습니다." : PendingText(pending));
        }
        catch (Exception ex)
        {
            nextCheck = DateTime.UtcNow.AddMinutes(15);
            if (lifetime.IsCancellationRequested) return;
            if (manual) Show(ErrorText(ex));
            else if (!warned && ex is UnauthorizedAccessException or CryptographicException or InvalidDataException)
            {
                warned = true;
                notify(ErrorText(ex));
            }
        }
        finally { busy = false; }
    }

    internal static string ErrorText(Exception ex) => ex switch
    {
        UnauthorizedAccessException or IOException =>
            "업데이트 파일을 저장할 수 없습니다. 실행 폴더의 쓰기 권한과 여유 공간을 확인해 주세요.",
        HttpRequestException or OperationCanceledException =>
            "GitHub에 연결하지 못했습니다. 인터넷 연결을 확인하고 다시 시도해 주세요.",
        CryptographicException or InvalidDataException or FormatException or System.Text.Json.JsonException =>
            "업데이트 파일을 검증할 수 없어 설치하지 않았습니다. 기존 버전을 계속 사용합니다.",
        _ => "업데이트를 준비하지 못했습니다. 기존 버전을 계속 사용합니다."
    };

    private async Task Apply()
    {
        busy = true;
        try
        {
            if (await UpdateInstaller.HandOff(files, CanRestart, lifetime.Token)) exit();
            else nextApply = DateTime.UtcNow.AddSeconds(30);
        }
        catch
        {
            pending = null;
            nextCheck = DateTime.UtcNow.AddHours(3);
            if (!lifetime.IsCancellationRequested)
            {
                const string message = "업데이트 도우미가 준비되지 않아 기존 버전을 유지합니다. 실행 폴더 권한과 보안 프로그램의 알림을 확인해 주세요.";
                if (requested) Show(message);
                else notify(message);
            }
        }
        finally { busy = false; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { lifetime.Cancel(); }
        finally { lifetime.Dispose(); }
    }
}
