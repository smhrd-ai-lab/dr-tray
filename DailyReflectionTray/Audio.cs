using NAudio.Wave;

namespace DailyReflectionTray;

internal sealed record Clip(string Group, string Path)
{
    public override string ToString() => $"{Group}     {System.IO.Path.GetFileNameWithoutExtension(Path)}";
}

internal sealed class Library(string root)
{
    private Clip[] Files(string folder, string group)
    {
        try
        {
            return Directory.GetFiles(Path.Combine(root, "use", folder), "*.mp3")
                .Order(StringComparer.Ordinal).Select(f => new Clip(group, f)).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    internal Clip Chime { get; } = new("차임벨", Path.Combine(root, "01-Chime.mp3"));
    internal Clip[] Male => Files(@"normal\male", "일반 · 남성");
    internal Clip[] Female => Files(@"normal\female", "일반 · 여성");
    internal Clip[] Rare => Files("rare", "희귀");
    internal Clip[] Preview() => [Chime, .. Male, .. Female, .. Rare];

    internal Clip[] Start(Func<int, int> next)
    {
        var pool = next(4) == 0 ? Rare : next(2) == 0 ? Male : Female;
        return pool.Length == 0 ? [Chime] : [Chime, pool[next(pool.Length)]];
    }
}

// All queue changes run on the WinForms thread. Discard callbacks from superseded previews.
internal sealed class Player : IDisposable
{
    private WaveOutEvent? output;
    private AudioFileReader? reader;
    private bool scheduled;
    internal event Action<string>? Status;

    internal void Preview(Clip clip)
    {
        if (scheduled) { Status?.Invoke("시작 안내가 끝나면 미리 들을 수 있습니다."); return; }
        Stop();
        Play(new Queue<Clip>([clip]));
    }

    internal void Start(Clip[] clips)
    {
        Stop();
        scheduled = true;
        Play(new Queue<Clip>(clips));
    }

    private void Play(Queue<Clip> queue)
    {
        while (queue.TryDequeue(out var clip))
        {
            try
            {
                reader = new AudioFileReader(clip.Path) { Volume = 0.7f };
                var current = output = new WaveOutEvent();
                current.Init(reader);
                current.PlaybackStopped += (_, e) =>
                {
                    if (current != output) return;
                    Release();
                    if (e.Exception != null && queue.Count == 0) { Failed(); return; }
                    Play(queue);
                };
                current.Play();
                Status?.Invoke(scheduled ? "시작 안내 재생 중" : $"재생 중   {Path.GetFileNameWithoutExtension(clip.Path)}");
                return;
            }
            catch
            {
                Release();
                if (queue.Count == 0) { Failed(); return; }
            }
        }
        scheduled = false;
        Status?.Invoke("재생이 끝났습니다.");
    }

    private void Failed()
    {
        scheduled = false;
        Status?.Invoke("파일 또는 오디오 장치를 확인해 주세요.");
    }

    private void Release()
    {
        var old = output;
        output = null;
        old?.Dispose();
        reader?.Dispose();
        reader = null;
    }

    private void Stop()
    {
        scheduled = false;
        Release();
        Status?.Invoke("재생을 멈췄습니다.");
    }
    internal void StopPreview() { if (!scheduled) Stop(); }
    internal void StopAnnouncement() { if (scheduled) Stop(); }
    public void Dispose() => Stop();
}
