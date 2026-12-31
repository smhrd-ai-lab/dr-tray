using DailyReflectionTray;
using System.Diagnostics;

internal static partial class Tests
{
    static void TestMonitorMenu()
    {
        var primary = new MonitorInfo(@"\\.\DISPLAY1", true, new(0,0,1920,1080), new(0,0,1920,1040));
        var left = new MonitorInfo(@"\\.\DISPLAY2", false, new(-1600,-120,1600,900), new(-1600,-120,1600,860));
        var right = new MonitorInfo(@"\\.\DISPLAY3", false, new(1920,50,1280,1024), new(1920,50,1280,984));
        var above = new MonitorInfo(@"\\.\DISPLAY4", false, new(0,-900,1600,900), new(0,-870,1600,870));
        Assert(Displays.Resolve([primary], null) == new DisplayPair(primary, primary), "single monitor");
        var transitioning = Displays.Resolve([], null);
        Assert(transitioning.Notice == transitioning.Chrome, "display mode transition");
        Assert(Displays.Resolve([right,primary,left], null) == new DisplayPair(primary, left), "leftmost default");
        Assert(Displays.Notice(left.Area) == new Rectangle(-1440, 0, 1280, 619), "negative coordinates");
        Assert(above.Label(primary.Bounds).Contains("위쪽") && right.Label(primary.Bounds).Contains("오른쪽"), "layout labels");

        var dir = Directory.CreateTempSubdirectory("TrayDisplays");
        var config = Path.Combine(dir.FullName, "displays.json");
        try
        {
            MonitorInfo[] screens = [primary,left];
            var messages = new List<string>();
            DisplaySelector Load()
            {
                var selector = new DisplaySelector(new Storage(dir.FullName), () => screens, messages.Add);
                selector.Load();
                return selector;
            }
            var selector = Load();
            using var menu = new ToolStripMenuItem("안내 화면 모니터");
            int changes = 0;
            ToolStripMenuItem[] Items()
            {
                selector.Populate(menu, () => changes++);
                var choices = menu.DropDownItems.OfType<ToolStripMenuItem>().Where(i => i.Enabled).ToArray();
                Assert(choices.Length == screens.Length && choices.Count(i => i.Checked) == 1, "one active choice");
                return choices;
            }
            var items = Items();
            Assert(items[0].Checked && items[1].Text!.Contains("왼쪽"), "initial menu");
            items[1].PerformClick();
            Assert(changes == 1 && selector.Current == new DisplayPair(left,primary), "swap on selection");
            selector = Load();
            Assert(Items()[1].Checked && selector.Current == new DisplayPair(left,primary), "persist after restart");
            screens = [primary];
            Assert(Items()[0].Checked && selector.Current == new DisplayPair(primary,primary), "unplug");
            screens = [primary,right,left];
            Assert(Items()[2].Checked && selector.Current == new DisplayPair(left,primary), "reconnect after reorder");
            Items()[1].PerformClick();
            Assert(selector.Current == new DisplayPair(right,primary), "third monitor selectable");
            Items()[0].PerformClick();
            Assert(Load().Current == new DisplayPair(primary,right), "swap back to same secondary");
            var stale = Items()[1];
            screens = [primary,left];
            stale.PerformClick();
            Assert(messages.Count == 1 && changes == 3 && selector.Current == new DisplayPair(primary,left), "stale menu");
            File.WriteAllText(config, "bad data");
            selector = Load();
            Assert(messages.Count == 2 && selector.Current == new DisplayPair(primary,left), "damaged setting");
            File.Delete(config);
            Directory.CreateDirectory(config);
            Items()[1].PerformClick();
            Assert(messages.Count == 3 && changes == 3 && selector.Current == new DisplayPair(primary,left),
                "write error leaves current pair unchanged");
        }
        finally
        {
            if (Directory.Exists(config)) Directory.Delete(config);
            else File.Delete(config);
            File.Delete(config + ".tmp");
            dir.Delete();
        }
        Console.WriteLine("PASS monitor menu, saved swap, one/three screens, unplug/reconnect, corrupt and unwritable settings");
    }

    private static async Task AssertChromeScreen(Process process, MonitorInfo expected)
    {
        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(100);
            process.Refresh();
            if (process.MainWindowHandle != 0 && Screen.FromHandle(process.MainWindowHandle).DeviceName == expected.Device)
            {
                Console.WriteLine($"PASS Chrome on {expected.Device}: {expected.Area}");
                return;
            }
        }
        throw new Exception("Chrome was not on " + expected.Device);
    }
}
