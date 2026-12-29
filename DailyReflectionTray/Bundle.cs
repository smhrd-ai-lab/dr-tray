using Microsoft.Playwright;
using NAudio.Wave;

namespace DailyReflectionTray;

internal static class Bundle
{
    // IncludeAllContentForSelfExtract places our managed assembly alongside assets and the driver.
    internal static string Root => Path.GetDirectoryName(typeof(Bundle).Assembly.Location) is { Length: > 0 } dir
        ? dir : AppContext.BaseDirectory;

    // Offline deployment smoke test. Never open account storage, start the scheduler or play audio.
    internal static int Verify()
    {
        int stage = 10;
        try
        {
            ApplicationConfiguration.Initialize();
            using var icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
            if (icon == null) return stage;
            stage = 11;
            using var logo = Image.FromFile(Path.Combine(Root, "assets", "daily-reflection-logo.png"));
            var library = new Library(Path.Combine(Root, "assets", "audio"));
            stage = 12;
            if (library.Male.Length != 10 || library.Female.Length != 10 || library.Rare.Length != 13) return stage;
            stage = 13;
            foreach (var clip in library.Preview())
            {
                using var sound = new AudioFileReader(clip.Path);
                if (sound.Read(new float[4096], 0, 4096) == 0) return stage;
            }
            stage = 14;
            using var driver = Playwright.CreateAsync().GetAwaiter().GetResult();
            stage = 15;
            CheckBrowser(driver).GetAwaiter().GetResult();
            return 0;
        }
        catch { return stage; }
    }

    private static async Task CheckBrowser(IPlaywright driver)
    {
        await using var browser = await driver.Chromium.LaunchAsync(new()
        {
            Channel = "chrome", Headless = true, ChromiumSandbox = true
        });
        await using var context = await browser.NewContextAsync(new() { Offline = true });
        var page = await context.NewPageAsync();
        await page.SetContentAsync("<title>DailyReflectionTray</title>");
        if (await page.TitleAsync() != "DailyReflectionTray") throw new InvalidOperationException();
    }
}
