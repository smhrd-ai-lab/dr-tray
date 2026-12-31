using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Playwright;

namespace DailyReflectionTray;

internal sealed class LoginIssue(string message) : Exception(message);

internal static class Site
{
    internal const string Production = "https://dr.smhrd.or.kr";
    private sealed record Identity(string AccountId, string Role, string? CourseId, bool? IsActive, bool? MustChangePassword);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static string Explain(int status, string? reason) => (status, reason) switch
    {
        (401, "ACCOUNT_INACTIVE") => "비활성 계정입니다. 담당자에게 문의해 주세요.",
        (401, "LOGIN_FAILED") => "아이디 또는 비밀번호를 확인해 주세요.",
        (401, _) => "로그인 세션을 확인할 수 없습니다.",
        (403, _) => "로그인 요청의 사이트 주소가 허용되지 않았습니다.",
        (415 or 422, _) => "로그인 입력값 또는 요청 형식을 확인해 주세요.",
        (429, _) => "로그인 시도가 제한됐습니다. 잠시 후 다시 시도해 주세요.",
        (>= 300 and < 400, _) => "예상하지 않은 주소 이동을 차단했습니다.",
        (>= 500, _) => "사이트 서버 오류입니다. 잠시 후 다시 시도해 주세요.",
        _ => "사이트가 예상과 다른 응답을 보냈습니다."
    };

    private static async Task<Identity> Read(IAPIResponse response)
    {
        try
        {
            JsonElement body;
            try { body = await response.JsonAsync() ?? default; }
            catch (JsonException) { throw new LoginIssue(Explain(response.Status, null)); }
            if (body.ValueKind != JsonValueKind.Object) throw new LoginIssue(Explain(response.Status, null));
            if (response.Status != 200 || !body.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True)
            {
                var reason = body.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
                    error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object &&
                    details.TryGetProperty("reason", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                throw new LoginIssue(Explain(response.Status, reason));
            }
            if (!body.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("account", out var raw) || raw.ValueKind != JsonValueKind.Object ||
                raw.Deserialize<Identity>(Json) is not { MustChangePassword: not null } identity ||
                string.IsNullOrWhiteSpace(identity.AccountId))
                throw new LoginIssue(Explain(200, null));
            return identity;
        }
        finally { await response.DisposeAsync(); }
    }

    // Authenticate before creating a visible Chrome window. Only this login's
    // cookies are transferred to the new browser context, never to a file.
    internal static async Task<(bool Change, string State)> Authenticate(IPlaywright driver, Account account, string origin)
    {
        if (origin != Production && !new Uri(origin).IsLoopback) throw new InvalidOperationException();
        await using var api = await driver.APIRequest.NewContextAsync();
        var login = await Read(await api.PostAsync(origin + "/api/auth/login", new()
        {
            Headers = new Dictionary<string, string> { ["Origin"] = origin, ["Content-Type"] = "application/json" },
            DataObject = new { loginId = account.Id, password = account.Password, rememberMe = false },
            MaxRedirects = 0, Timeout = 15000
        }));
        var me = await Read(await api.GetAsync(origin + "/api/auth/me", new() { MaxRedirects = 0, Timeout = 15000 }));
        if (me.IsActive != true || login.IsActive == false) throw new LoginIssue("활성화된 계정인지 확인해 주세요.");
        if (login with { IsActive = true } != me) throw new LoginIssue("로그인 정보와 세션의 계정이 일치하지 않습니다.");
        if (me.Role != "INSTRUCTOR") throw new LoginIssue("강사 계정만 사용할 수 있습니다.");
        bool change = me.MustChangePassword == true;
        if (!change && string.IsNullOrWhiteSpace(me.CourseId)) throw new LoginIssue("담당 과정이 배정되지 않았습니다.");
        return (change, await api.StorageStateAsync());
    }

    internal static async Task Navigate(IPage page, string origin, bool change)
    {
        await page.GotoAsync(origin + "/", new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 20000 });
        await page.WaitForURLAsync(url => new Uri(url).GetLeftPart(UriPartial.Path).TrimEnd('/') ==
            origin + (change ? "/password" : "/status"), new() { Timeout = 15000 });
    }
}

internal static class Placement
{
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after,
        int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out RECT rect);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    // Resolve only the process belonging to this Playwright launch, even with other Chrome windows open.
    internal static async Task<Process> BrowserProcess(IBrowser browser)
    {
        var cdp = await browser.NewBrowserCDPSessionAsync();
        JsonElement? info;
        try { info = await cdp.SendAsync("SystemInfo.getProcessInfo"); }
        finally { await cdp.DetachAsync(); }
        int pid = info!.Value.GetProperty("processInfo").EnumerateArray()
            .First(p => p.GetProperty("type").GetString() == "browser").GetProperty("id").GetInt32();
        return Process.GetProcessById(pid);
    }

    internal static async Task Move(IBrowser browser, Rectangle target)
    {
        using var process = await BrowserProcess(browser);
        for (int attempt = 0; attempt < 20; attempt++)
        {
            process.Refresh();
            var window = process.MainWindowHandle;
            if (window != 0)
            {
                ShowWindowAsync(window, 9); // SW_RESTORE
                await Task.Delay(60);
                SetWindowPos(window, 0, target.Left + 20, target.Top + 20, target.Width - 40, target.Height - 40, 0x0014);
                await Task.Delay(90);
                if (GetWindowRect(window, out var rect) &&
                    target.Contains((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2))
                {
                    ShowWindowAsync(window, 3); // SW_MAXIMIZE
                    return;
                }
            }
            await Task.Delay(100);
        }
        throw new LoginIssue("Chrome 창을 지정 화면으로 옮기지 못했습니다. 모니터 설정을 확인해 주세요.");
    }
}

internal sealed class Chrome(Func<Rectangle> target) : IDisposable
{
    private IPlaywright? driver;
    private readonly HashSet<IBrowser> windows = [];
    private readonly SemaphoreSlim positioning = new(1, 1);
    private bool disposed;
    internal bool HasWindows => windows.Count > 0;

    internal Task PlaceNewWindow(IBrowser browser)
    {
        windows.Add(browser);
        return Position(browser);
    }

    // A menu change can arrive while Playwright is opening a window. Resolve the latest
    // destination inside the queue, so a slower earlier move cannot win the race.
    private async Task Position(IBrowser browser)
    {
        await positioning.WaitAsync();
        try
        {
            if (!disposed && windows.Contains(browser) && browser.IsConnected)
                await Placement.Move(browser, target());
        }
        finally { positioning.Release(); }
    }

    internal async Task<bool> Reposition()
    {
        bool success = true;
        foreach (var browser in windows.ToArray())
        {
            try { await Position(browser); }
            catch (Exception)
            {
                if (!disposed && browser.IsConnected && windows.Contains(browser)) success = false;
            }
        }
        return success;
    }

    internal async Task<bool> Open(Account account)
    {
        try { driver ??= await Playwright.CreateAsync(); }
        catch { throw new LoginIssue("내장 브라우저 드라이버를 시작하지 못했습니다. 임시 폴더 권한과 여유 공간을 확인해 주세요."); }
        if (disposed) { driver.Dispose(); throw new ObjectDisposedException(nameof(Chrome)); }
        var (change, state) = await Site.Authenticate(driver, account, Site.Production);
        ObjectDisposedException.ThrowIf(disposed, this);
        IBrowser browser;
        try
        {
            var area = target();
            browser = await driver.Chromium.LaunchAsync(new()
            {
                Channel = "chrome", Headless = false, ChromiumSandbox = true,
                Args = [$"--window-position={area.Left + 20},{area.Top + 20}"]
            });
        }
        catch { throw new LoginIssue("Google Chrome을 시작할 수 없습니다. 설치 상태를 확인해 주세요."); }

        var ui = SynchronizationContext.Current!;
        browser.Disconnected += (_, _) => ui.Post(_ => windows.Remove(browser), null);
        try
        {
            var context = await browser.NewContextAsync(new() { ViewportSize = ViewportSize.NoViewport, StorageState = state });
            var page = await context.NewPageAsync();
            await PlaceNewWindow(browser);
            await Site.Navigate(page, Site.Production, change);
            context.Page += (_, p) => Track(p);
            Track(page);
            return change;

            void Track(IPage tab)
            {
                tab.Close += (_, _) => ui.Post(async _ =>
                {
                    if (!disposed && context.Pages.Count == 0) await Close(browser);
                }, null);
            }
        }
        catch
        {
            await Close(browser);
            throw;
        }
    }

    private async Task Close(IBrowser browser)
    {
        windows.Remove(browser);
        try { await browser.CloseAsync(); } catch (Exception) when (disposed || !browser.IsConnected) { } catch (PlaywrightException) { }
    }

    public void Dispose()
    {
        disposed = true;
        driver?.Dispose();
    }
}
