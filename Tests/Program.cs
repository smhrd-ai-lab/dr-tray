using DailyReflectionTray;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using NAudio.Wave;
using System.Net;
using System.Text.Json;

internal static partial class Tests
{
    private static readonly string Root = AppContext.BaseDirectory;
    static void Assert(bool value, string label)
    {
        if (!value) throw new Exception(label);
    }

    [STAThread]
    static async Task<int> Main(string[] args)
    {
        try
        {
            await Run(args);
            return 0;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            Console.Error.WriteLine("FAIL DPAPI: Windows 사용자 프로필에서 암호화할 수 없습니다. 로그인한 사용자 환경에서 다시 검사하세요.");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    static async Task Run(string[] args)
    {
        if (args is ["verify-release", var directory]) { await VerifyRelease(directory); return; }
        if (args.Contains("browser")) { await Browser(); return; }
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        TestTrayShutdown();
        TestMonitorMenu();
        TestUpdates();
        TestManualItem();
        TestLoginFlow();
        const string command = "\"C:\\교실 앱\\DailyReflectionTray.exe\"";
        Assert(Storage.DesiredCommand(false, null, command) == command, "first launch starts with Windows");
        Assert(Storage.DesiredCommand(true, null, command) == null, "explicit disable persists");
        Assert(Storage.DesiredCommand(true, "old-path", command) == command, "portable app moved");
        var monday = new DateTime(2026, 12, 21);
        Console.WriteLine("PASS startup default, opt-out, moving EXE");
        string last = "";
        int runs = 0;
        for (int i = 0; i < 7 * 86400; i++)
        {
            var now = monday.AddSeconds(i);
            bool expected = now.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) &&
                now.Minute == 30 && now.Second == 0 && (now.Hour == 12 || now.Hour == (i < 86400 ? 16 : 17));
            var due = Schedule.Due(now, last);
            Assert(expected == due.HasValue, now.ToString());
            if (due is not Session s) continue;
            Assert(s.Period == (now.Hour == 12 ? "오전 회고" : "오후 회고"), "period");
            last = s.Key;
            Assert(Schedule.Due(now, last) is null && Schedule.Due(now.AddMinutes(4), last) is null, "duplicate");
            Assert(Schedule.Due(now.AddMinutes(7), "") is Session late && !late.OnTime(now.AddMinutes(7)) &&
                late.End == now.AddMinutes(20), "late");
            Assert(Schedule.Due(now.AddMinutes(20), "") is null, "past");
            runs++;
        }
        Assert(runs == 10 && Schedule.Next(monday.AddDays(5)).Start == monday.AddDays(7).AddHours(12.5), "week");
        Console.WriteLine("PASS schedule: 604800 seconds, 10 starts, no end or pre-end notices, resume/restart");
        var lib = new Library(Path.Combine(Root, "assets", "audio"));
        Assert(lib.Male.Length == 10 && lib.Female.Length == 10 && lib.Rare.Length == 13, "library size");
        foreach (var clip in lib.Preview())
        {
            using var file = new AudioFileReader(clip.Path);
            var buffer = new float[8192];
            long samples = 0;
            int length;
            while ((length = file.Read(buffer, 0, buffer.Length)) > 0) samples += length;
            Assert(samples > 0, "decode " + clip.Path);
        }
        // Exhaust a common denominator of 4 x 2 x 130 independent inputs.
        Dictionary<DailyReflectionTray.Clip, int> counts = [];
        for (int r = 0; r < 4; r++)
        for (int sex = 0; sex < 2; sex++)
        for (int n = 0; n < 130; n++)
        {
            int stage = 0;
            var sequence = lib.Start(bound =>
            {
                if (stage++ == 0)
                {
                    Assert(bound == 4, "rare draw must have four equal outcomes");
                    return r;
                }
                return bound == 2 ? sex : n % bound;
            });
            Assert(sequence.Length == 2 && sequence[0] == lib.Chime, "order");
            counts[sequence[1]] = counts.GetValueOrDefault(sequence[1]) + 1;
        }
        Assert(lib.Male.Concat(lib.Female).All(clip => counts[clip] == 39) &&
            lib.Rare.All(clip => counts[clip] == 20), "probabilities");
        Console.WriteLine("PASS 34 MP3 decodes, chime first, 390 male / 390 female / 260 rare, equal within groups");

        var dir = Directory.CreateTempSubdirectory("DailyReflectionTest");
        var storage = new Storage(dir.FullName);
        var fake = new Account("test-only", Guid.NewGuid().ToString());
        storage.Save(fake);
        Assert(storage.Read()?.Password == fake.Password && !File.ReadAllText(Path.Combine(dir.FullName, "account.dat")).Contains(fake.Password), "DPAPI");
        storage.Save(new("replacement", "fake"));
        Assert(storage.Read()?.Id == "replacement", "replace");
        storage.Delete();
        Assert(storage.Read() == null, "delete");
        var session = new Session(monday.AddHours(12.5));
        storage.Mark(session);
        Assert(new Storage(dir.FullName).Last == session.Key, "persist");
        File.Delete(Path.Combine(dir.FullName, "last-start.txt"));
        dir.Delete();
        Console.WriteLine("PASS DPAPI save, read, replace, delete and schedule persistence");
        var primary = new Rectangle(0,0,1920,1040);
        Assert(Displays.Notice(primary) == new Rectangle(192, 146, 1536, 748), "size");
        var primaryArea = Screen.PrimaryScreen!.WorkingArea;
        using var player = new Player();
        using var notice = new Notice(session, session.Start, primaryArea);
        using var preview = new PreviewDialog(lib,player);
        using var account = new AccountDialog(storage, null, (_, _) => { });
        account.Present(false, null, false);
        using var about = new AboutDialog();
        var assemblyVersion = typeof(AppInfo).Assembly.GetName().Version!;
        Assert(AppInfo.Version == $"v{assemblyVersion.ToString(3)}" && AppInfo.DisplayName.Length <= 63, "tray version");
        var labels = about.Controls.OfType<Label>().ToDictionary(c => c.Text.Replace("\n", " "));
        Assert(about.Text.Contains(AppInfo.Version) && labels.ContainsKey(AppInfo.Description) &&
            labels.ContainsKey(AppInfo.Copyright), "about metadata");
        Assert(!labels[AppInfo.Product].Bounds.IntersectsWith(labels[AppInfo.Version].Bounds), "version badge layout");
        foreach (var window in new Form[]{notice,preview,account,about})
        {
            window.Opacity = 0;
            window.Show();
            if (window == notice)
            {
                Assert(window.Bounds == Displays.Notice(primaryArea), "actual primary monitor");
                window.Bounds = new Rectangle(20,20,960,540);
            }
            using var bmp = new Bitmap(window.Width, window.Height);
            window.DrawToBitmap(bmp, new Rectangle(Point.Empty, window.Size));
            window.Close();
            bmp.Save(Path.Combine(Root, window.GetType().Name + ".png"));
        }
        Console.WriteLine($"PASS primary display {primaryArea}, 4 dialog renders, {AppInfo.DisplayName}");
        TestAlerts(lib, session);
    }

    static void TestManualItem()
    {
        const string url = "https://auth.smhrd.or.kr/manual/dr-tray/";
        var requests = new List<System.Diagnostics.ProcessStartInfo>();
        var messages = new List<string>();
        using var item = Tray.CreateManualItem(start => { requests.Add(start); return null; }, messages.Add);
        Assert(item.Text == "사용 매뉴얼" && requests.Count == 0, "manual menu");
        item.PerformClick();
        Assert(requests is [{ UseShellExecute: true, FileName: url, Arguments: "" }] && messages.Count == 0,
            "manual opens directly in the default browser");

        using var unavailable = Tray.CreateManualItem(_ => throw new System.ComponentModel.Win32Exception(1155), messages.Add);
        unavailable.PerformClick();
        Assert(messages.Count == 1 && messages[0].Contains(url), "manual fallback address");
        Console.WriteLine("PASS manual menu click, direct browser URL, missing browser fallback");
    }

    static void TestAlerts(Library library, Session scheduled)
    {
        var calls = new List<string>();
        var opens = new List<DateTime>();
        var monitors = Displays.Connected();
        var layout = Displays.Resolve(monitors, null);
        var swapped = Displays.Resolve(monitors, new DisplayChoice(layout.Chrome.Device, null));
        using var alerts = new Alerts(library, clips =>
        {
            Assert(clips.Length == 2 && clips[0] == library.Chime &&
                library.Preview().Skip(1).Contains(clips[1]), "test chime and one announcement");
            calls.Add("play");
        }, () => calls.Add("stop"), end =>
        {
            calls.Add("open");
            opens.Add(end);
        }, () => layout.Notice.Area);

        var weekend = scheduled.Start.AddDays(-1).AddHours(5);
        Assert(Schedule.Due(weekend, "") is null, "no Sunday schedule");
        alerts.Test(weekend);
        var test = alerts.Current!;
        test.Opacity = 0;
        Assert(test.Visible && test.Text.Contains("테스트 작동") &&
            test.Until == weekend.AddMinutes(20) && opens.SequenceEqual([test.Until]), "immediate weekend test");
        Assert(test.Bounds == Displays.Notice(layout.Notice.Area), "test on default screen");
        layout = swapped;
        test.PlaceOn(layout.Notice.Area);
        Assert(test.Bounds == Displays.Notice(layout.Notice.Area) && test.Until == weekend.AddMinutes(20)
            && calls.SequenceEqual(["play", "open"]), "move existing test without restarting");
        alerts.Test(weekend.AddSeconds(1));
        Assert(alerts.Current == test && calls.SequenceEqual(["play", "open"]), "prevent duplicate test");
        test.Bounds = new Rectangle(20, 20, 960, 540);
        using (var bmp = new Bitmap(test.Width, test.Height))
        {
            test.DrawToBitmap(bmp, new Rectangle(Point.Empty, test.Size));
            bmp.Save(Path.Combine(Root, "TestNotice.png"));
        }
        test.Controls.OfType<Button>().Single(b => b.Text == "테스트 닫기").PerformClick();
        Assert(alerts.Current == null && calls.SequenceEqual(["play", "open", "stop"]), "dismiss test");

        calls.Clear();
        alerts.Test(scheduled.Start.AddSeconds(-1));
        var before = alerts.Current!;
        before.Opacity = 0;
        alerts.Start(scheduled, scheduled.Start);
        var real = alerts.Current!;
        real.Opacity = 0;
        Assert(real.Bounds == Displays.Notice(swapped.Notice.Area), "scheduled notice on selected monitor");
        Console.WriteLine($"PASS live test relocation and scheduled notice on {swapped.Notice.Device}: {real.Bounds}");
        Assert(before.IsDisposed && !real.Text.Contains("테스트") && real.Until == scheduled.End &&
            calls.SequenceEqual(["play", "open", "stop", "play", "open"]), "scheduled start takes priority");
        alerts.Test(scheduled.Start.AddMinutes(1));
        Assert(alerts.Current == real && calls.Count == 5, "keep active scheduled notice");
        alerts.Refresh(scheduled.End);
        Assert(alerts.Current == null && calls.Count == 5, "close scheduled notice");

        calls.Clear();
        alerts.Test(weekend);
        alerts.Current!.Opacity = 0;
        alerts.Refresh(weekend.AddMinutes(20));
        Assert(alerts.Current == null && calls.SequenceEqual(["play", "open", "stop"]), "expire test");
        calls.Clear();
        alerts.Start(scheduled, scheduled.Start.AddMinutes(3));
        alerts.Current!.Opacity = 0;
        Assert(calls.SequenceEqual(["open"]) && opens.Last() == scheduled.End, "late start stays silent");
        Console.WriteLine("PASS test notice, audio and login dispatch, duplicate click, dismissal, expiry and scheduled priority");
    }

    static async Task Browser()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        await using var app = builder.Build();
        string origin = "", scenario = "ok";
        var ok = File.ReadAllText(Path.Combine(Root,"api","login-ok.json"));
        var change = File.ReadAllText(Path.Combine(Root,"api","password-required.json"));
        var fail = File.ReadAllText(Path.Combine(Root,"api","login-failed.json"));
        int posts = 0;
        string Identity() => scenario switch
        {
            "change" => change,
            "student" => ok.Replace("INSTRUCTOR","STUDENT"),
            "unassigned" => ok.Replace("\"800001\"", "null"),
            _ => ok
        };
        app.MapPost("/api/auth/login", async (HttpContext c) =>
        {
            posts++;
            using var doc = await JsonDocument.ParseAsync(c.Request.Body);
            var json = doc.RootElement;
            if (c.Request.Headers.Origin != origin || json.GetProperty("rememberMe").ValueKind != JsonValueKind.False ||
                json.GetProperty("password").GetString() != " fake " || json.GetProperty("loginId").GetString() != "demo")
                return Results.StatusCode(422);
            if (scenario == "redirect") return Results.Redirect("/blocked", preserveMethod:true);
            if (scenario == "failed") return Results.Text(fail, "application/json",statusCode:401);
            if (scenario == "inactive") return Results.Text(fail.Replace("LOGIN_FAILED","ACCOUNT_INACTIVE"), "application/json",statusCode:401);
            if (scenario == "limited") return Results.StatusCode(429);
            c.Response.Cookies.Append("demo-session", "ok", new CookieOptions { HttpOnly=true, Path="/api" });
            return Results.Text(Identity(), "application/json");
        });
        app.MapGet("/api/auth/me", (HttpContext c) => c.Request.Cookies["demo-session"] == "ok" ?
            Results.Text(scenario == "mismatch" ? ok.Replace("900001","900002") : Identity(), "application/json") : Results.Unauthorized());
        app.MapGet("/", () => Results.Content("<script>fetch('/api/auth/me').then(r=>r.json()).then(j=>location.replace(j.data.account.mustChangePassword?'/password':'/status'))</script>", "text/html"));
        app.MapGet("/status", () => "Mock instructor");
        app.MapGet("/password", () => "Mock password");
        await app.StartAsync();
        origin = app.Urls.Single();
        using var pw = await Playwright.CreateAsync();
        var demo = new Account("demo"," fake ");
        scenario = "failed";
        try { await Site.Authenticate(pw, demo, origin); throw new Exception("expected invalid password"); }
        catch (LoginIssue ex) { Assert(ex.Message.Contains("비밀번호") && posts == 1, "error before Chrome"); }
        scenario = "ok";
        var auth = await Site.Authenticate(pw, demo, origin);
        Assert(!auth.Change && posts == 2, "single corrected login before Chrome");
        await using var browser = await pw.Chromium.LaunchAsync(new() { Channel="chrome", Headless=false, ChromiumSandbox=true });
        Console.WriteLine($"Chrome {browser.Version}, screens {Screen.AllScreens.Length}");
        await using var context = await browser.NewContextAsync(new(){ ViewportSize = ViewportSize.NoViewport, StorageState = auth.State });
        var page = await context.NewPageAsync();
        var monitors = Displays.Connected();
        var initial = Displays.Resolve(monitors, null);
        var layout = initial;
        using var managed = new Chrome(() => layout.Chrome.Area);
        await managed.PlaceNewWindow(browser);
        await Site.Navigate(page,origin,false);
        using (var process = await Placement.BrowserProcess(browser))
        {
            await AssertChromeScreen(process, initial.Chrome);
            string url = page.Url;
            var navigations = 0;
            page.FrameNavigated += (_, _) => navigations++;
            foreach (var monitor in monitors.Where(m => !m.Primary).Append(initial.Notice))
            {
                layout = Displays.Resolve(monitors, new DisplayChoice(monitor.Device, null));
                Assert(await managed.Reposition(), "move existing Chrome");
                await AssertChromeScreen(process, layout.Chrome);
                Assert(!page.IsClosed && page.Url == url && navigations == 0 && posts == 2, "no reload or extra login");
            }
        }
        await using var other = await browser.NewContextAsync();
        Assert((await other.APIRequest.GetAsync(origin+"/api/auth/me")).Status == 401, "isolation");
        scenario = "change";
        var required = await Site.Authenticate(pw, demo, origin);
        Assert(required.Change, "password");
        await using var reset = await browser.NewContextAsync(new() { StorageState = required.State });
        var page2 = await reset.NewPageAsync();
        await Site.Navigate(page2,origin,true);
        await page2.CloseAsync();
        Assert(!page.IsClosed && page.Url.EndsWith("/status"), "old window");
        Console.WriteLine("PASS login, cookie sharing + isolation, status, password, keeping previous page");
        foreach (var (test,part) in new[] { ("student","강사"), ("unassigned","과정"), ("failed","비밀번호"), ("inactive","비활성"),
            ("limited","제한"), ("redirect","차단"), ("mismatch","일치") })
        {
            scenario = test;
            int before = posts;
            try { await Site.Authenticate(pw,demo,origin); throw new Exception(test); }
            catch(LoginIssue ex) { Assert(ex.Message.Contains(part) && posts == before + 1, test + " " + ex.Message); }
        }
        Console.WriteLine("PASS invalid role, unassigned, failed, inactive, 429, blocked redirect, mismatch, no retries");
        await app.StopAsync();
    }
}

