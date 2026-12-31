namespace DailyReflectionTray;

internal readonly record struct MonitorInfo(string Device, bool Primary, Rectangle Bounds, Rectangle Area)
{
    internal string Label(Rectangle primary)
    {
        const string prefix = @"\\.\DISPLAY";
        string number = Device.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? Device[prefix.Length..] : "";
        string role = Primary ? "주 모니터" : "보조 모니터";
        string direction = Bounds.Right <= primary.Left ? " · 왼쪽" : Bounds.Left >= primary.Right ? " · 오른쪽"
            : Bounds.Bottom <= primary.Top ? " · 위쪽" : Bounds.Top >= primary.Bottom ? " · 아래쪽" : "";
        return $"{role} {number}{direction}  ({Bounds.Width} × {Bounds.Height})";
    }
}

internal sealed record DisplayChoice(string Notice, string? Secondary);
internal readonly record struct DisplayPair(MonitorInfo Notice, MonitorInfo Chrome);

internal static class Displays
{
    internal static MonitorInfo[] Connected() => Screen.AllScreens
        .Select(s => new MonitorInfo(s.DeviceName, s.Primary, s.Bounds, s.WorkingArea))
        .OrderByDescending(s => s.Primary).ThenBy(s => s.Bounds.Left).ThenBy(s => s.Bounds.Top).ToArray();

    // A missing device is a temporary fallback. Keep the saved choice for reconnection.
    internal static DisplayPair Resolve(MonitorInfo[] screens, DisplayChoice? choice)
    {
        if (screens.Length == 0)
        {
            // Windows can temporarily report no displays while switching projection modes.
            var fallback = new MonitorInfo("", true, SystemInformation.VirtualScreen, SystemInformation.WorkingArea);
            return new(fallback, fallback);
        }
        var primary = screens.FirstOrDefault(s => s.Primary, screens[0]);
        var notice = screens.FirstOrDefault(s => s.Device == choice?.Notice, primary);
        if (notice != primary) return new(notice, primary);

        var others = screens.Where(s => s != primary).OrderBy(s => s.Area.Left).ThenBy(s => s.Area.Top);
        var chrome = others.FirstOrDefault(s => s.Device == choice?.Secondary, others.FirstOrDefault(primary));
        return new(primary, chrome);
    }

    internal static Rectangle Notice(Rectangle area)
    {
        int w = area.Width * 80 / 100, h = area.Height * 72 / 100;
        return new(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }
}

internal sealed class DisplaySelector(Storage store, Func<MonitorInfo[]> connected, Action<string> notify)
{
    private DisplayChoice? choice;
    internal DisplayPair Current => Displays.Resolve(connected(), choice);

    internal void Load()
    {
        try { choice = store.ReadDisplays(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            choice = null;
            notify("저장한 모니터 설정을 읽을 수 없어 주 모니터에 안내를 표시합니다.");
        }
    }

    internal void Populate(ToolStripMenuItem menu, Action changed)
    {
        var screens = connected();
        var items = menu.DropDownItems;
        var oldItems = items.Cast<ToolStripItem>().ToArray();
        items.Clear();
        foreach (var old in oldItems) old.Dispose();
        if (screens.Length == 0)
        {
            items.Add(new ToolStripMenuItem("모니터 연결 확인 중") { Enabled = false });
            return;
        }
        var pair = Displays.Resolve(screens, choice);
        var primaryBounds = screens.FirstOrDefault(s => s.Primary, screens[0]).Bounds;
        foreach (var monitor in screens)
        {
            var item = new ToolStripMenuItem(monitor.Label(primaryBounds)) { Checked = monitor == pair.Notice };
            item.Click += (_, _) =>
            {
                var available = connected();
                if (!available.Contains(monitor))
                {
                    notify("모니터 연결이 바뀌었습니다. 메뉴를 다시 열어 선택해 주세요.");
                    return;
                }

                // When switching back to primary on a three-screen PC, use the same secondary for Chrome.
                var previous = Displays.Resolve(available, choice);
                var secondary = previous.Notice.Primary ? previous.Chrome : previous.Notice;
                var next = new DisplayChoice(monitor.Device, monitor.Primary
                    ? (secondary.Primary ? null : secondary.Device) : monitor.Device);
                try { store.SaveDisplays(next); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    notify("모니터 설정을 저장하지 못했습니다. 기존 배치를 유지합니다.");
                    return;
                }
                choice = next;
                changed();
            };
            items.Add(item);
        }
        items.Add(new ToolStripSeparator());
        items.Add(new ToolStripMenuItem(screens.Length == 1
            ? "안내와 Chrome 현황을 한 화면에 표시"
            : "Chrome 현황 → " + pair.Chrome.Label(primaryBounds)) { Enabled = false });
        if (choice != null && choice.Notice != pair.Notice.Device)
            items.Add(new ToolStripMenuItem("저장한 모니터 연결 해제 · 주 화면 사용 중") { Enabled = false });
    }
}
