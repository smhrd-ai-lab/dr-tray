namespace DailyReflectionTray;

// Only the scheduler owns the last-start record. A test uses the same presentation
// and login as a real start without going through the scheduler.
internal sealed class Alerts(Library library, Action<Clip[]> play, Action stopAnnouncement,
    Action<DateTime> openSite, Func<Rectangle> noticeArea) : IDisposable
{
    internal Notice? Current { get; private set; }

    internal void Refresh(DateTime now)
    {
        if (Current is not { } notice) return;
        if (now >= notice.Until) notice.Close();
        else notice.RefreshRemaining(now);
    }

    internal void Test(DateTime now)
    {
        if (Current is { } notice)
        {
            notice.Activate();
            return;
        }
        Start(new Session(now), now, isTest: true);
    }

    internal void Start(Session session, DateTime now, bool isTest = false)
    {
        // Close a rehearsal before the scheduled announcement starts playing.
        Current?.Close();
        var notice = new Notice(session, now, noticeArea(), isTest);
        Current = notice;
        notice.FormClosed += (_, _) =>
        {
            Current = null;
            if (isTest) stopAnnouncement();
        };
        notice.Show();
        if (session.OnTime(now)) play(library.Start(Random.Shared.Next));
        openSite(session.End);
    }

    public void Dispose() => Current?.Close();
}
