using System.Diagnostics;
using System.Security.Cryptography;

namespace DailyReflectionTray;

// Each transaction has new local events. No caller-supplied installation path or executable.
internal static class UpdateInstaller
{
    private const int TimeoutMs = 60_000;
    internal const string Replacing = @"Local\DailyReflectionTray.Replacing";
    internal static string EventName(Guid id, string phase) => $@"Local\DailyReflectionTray.{id:N}.{phase}";
    private static EventWaitHandle Create(Guid id, string phase) =>
        new(false, EventResetMode.ManualReset, EventName(id, phase));

    private static Process Start(string exe, params string[] args)
    {
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)!
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("Failed to start application.");
    }

    internal static bool WaitReady(Process child, WaitHandle ready, int timeoutMs, CancellationToken cancel)
    {
        long end = Environment.TickCount64 + timeoutMs;
        do
        {
            if (cancel.IsCancellationRequested || child.HasExited) return false;
            if (ready.WaitOne(100)) return !child.HasExited && !cancel.IsCancellationRequested;
        } while (Environment.TickCount64 < end);
        return false;
    }

    // Called on the tray thread. The process wait and both large file reads stay off the UI thread.
    internal static async Task<bool> HandOff(UpdateFiles files, Func<bool> stillIdle, CancellationToken cancel)
    {
        Guid id = Guid.NewGuid();
        using var ready = Create(id, "ready");
        using var apply = Create(id, "apply");
        using var abort = Create(id, "abort");
        using var child = await Task.Run(() =>
        {
            files.Prepare();
            File.Delete(files.Worker);
            File.Copy(files.App, files.Worker);
            using var source = File.OpenRead(files.App);
            using var copy = File.OpenRead(files.Worker);
            if (!SHA256.HashData(source).AsSpan().SequenceEqual(SHA256.HashData(copy))) throw new InvalidDataException();
            cancel.ThrowIfCancellationRequested();
            return Start(files.Worker, "--update", Environment.ProcessId.ToString(), id.ToString("N"));
        }, cancel);

        if (!await Task.Run(() => WaitReady(child, ready, TimeoutMs, cancel), cancel))
            throw new IOException("Updater did not start.");
        // Login or a scheduled session could have started during preparation.
        if (cancel.IsCancellationRequested || !stillIdle())
        {
            abort.Set();
            return false;
        }
        if (child.HasExited || !apply.Set()) throw new IOException("Updater stopped.");
        return true;
    }

    // Runs in the temporary copy, before taking the normal tray mutex.
    internal static int Run(int parentId, Guid id)
    {
        try
        {
            using var parent = Process.GetProcessById(parentId);
            using var ready = EventWaitHandle.OpenExisting(EventName(id, "ready"));
            using var apply = EventWaitHandle.OpenExisting(EventName(id, "apply"));
            using var abort = EventWaitHandle.OpenExisting(EventName(id, "abort"));
            var files = new UpdateFiles(parent.MainModule!.FileName);
            if (!string.Equals(files.Worker, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return 11;
            files.Prepare();
            byte[] oldHash;
            using (var original = File.OpenRead(files.App))
            using (var copy = File.OpenRead(files.Worker))
            {
                oldHash = SHA256.HashData(original);
                if (!oldHash.AsSpan().SequenceEqual(SHA256.HashData(copy))) return 12;
            }
            var release = ReleaseManifest.FromDisk(files.Manifest);
            if (release.Number <= ReleaseManifest.Installed) return 13;
            release.VerifyFile(files.Package);
            if (File.GetAttributes(files.App).HasFlag(FileAttributes.ReadOnly)) return 14;
            // Keep a double-click from racing the replacement after the old tray releases its mutex.
            using var replacing = new Mutex(false, Replacing, out bool exclusive);
            if (!exclusive) return 14;
            ready.Set();
            if (WaitHandle.WaitAny([abort, apply], 15_000) != 1 || !parent.WaitForExit(30_000)) return 15;

            // The only target is the verified parent executable, after that process has exited.
            return ReplaceAndStart(files, release, oldHash) ? 0 : 16;
        }
        catch { return 10; } // No approval means the tray stays running.
    }

    private static FileStream LockOriginal(string path, byte[] expected)
    {
        var stream = File.OpenRead(path);
        try
        {
            if (!SHA256.HashData(stream).AsSpan().SequenceEqual(expected)) throw new InvalidDataException();
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    internal static bool ReplaceAndStart(UpdateFiles files, ReleaseManifest release, byte[] oldHash,
        int timeoutMs = TimeoutMs)
    {
        try
        {
            // Record before switching. A broken release must not cause an automatic restart loop.
            File.Delete(files.Failed);
            using (var marker = new FileStream(files.Failed, FileMode.CreateNew))
            {
                marker.Write(System.Text.Encoding.ASCII.GetBytes(release.Sha256));
                marker.Flush(true);
            }
            using (LockOriginal(files.App, oldHash)) { }
            release.VerifyFile(files.Package);
            UpdateFiles.Discard(files.Backup);
            File.Replace(files.Package, files.App, files.Backup);
            using var locked = File.OpenRead(files.App);
            release.VerifyFile(files.App);
            Guid startup = Guid.NewGuid();
            using var ready = Create(startup, "started");
            using var child = Start(files.App, "--updated", startup.ToString("N"));
            if (!WaitReady(child, ready, timeoutMs, CancellationToken.None))
            {
                // Only the child we just started can be stopped, never Chrome or another tray.
                if (!child.HasExited && !ready.WaitOne(0))
                {
                    child.Kill();
                    if (!child.WaitForExit(10_000)) return false;
                }
                if (child.HasExited) throw new IOException("New tray did not initialize.");
            }
            UpdateFiles.Discard(files.Backup);
            UpdateFiles.Discard(files.Manifest);
            UpdateFiles.Discard(files.Failed);
            return true;
        }
        catch
        {
            // File.Replace can fail before or after creating the backup. Never launch unverified bytes.
            try
            {
                if (File.Exists(files.Backup) && !IsOriginal(files.App, oldHash))
                {
                    using (LockOriginal(files.Backup, oldHash)) { }
                    File.Move(files.Backup, files.App, true);
                }
                using var locked = LockOriginal(files.App, oldHash);
                using var previous = Start(files.App, "--restored");
            }
            catch { /* Preserve any remaining backup for manual recovery. */ }
            return false;
        }
    }

    private static bool IsOriginal(string path, byte[] hash)
    {
        try { using var file = LockOriginal(path, hash); return true; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }
}
