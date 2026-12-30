using DailyReflectionTray;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

internal static partial class Tests
{
    static void TestTrayShutdown()
    {
        foreach (bool fromMenu in new[] { true, false })
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, true);
                    // Use the real message loop and owner scope. Skip Start so tests never register
                    // startup, read credentials, check GitHub or trigger a scheduled session.
                    using var tray = new Tray();
                    int exits = 0;
                    tray.ThreadExit += (_, _) => exits++;
                    void OnIdle(object? sender, EventArgs args)
                    {
                        Application.Idle -= OnIdle;
                        if (fromMenu) tray.ExitItem.PerformClick();
                        else tray.Quit(); // callback after a successful updater hand-off
                    }
                    Application.Idle += OnIdle;
                    Application.Run(tray);
                    Assert(exits == 1 && tray.ExitItem.IsDisposed, "tray exited once and released menu");
                }
                catch (Exception error) { failure = error; }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert(thread.Join(TimeSpan.FromSeconds(10)), "tray exit timed out");
            if (failure != null) throw new Exception($"tray shutdown (menu={fromMenu}): {failure.Message}", failure);
        }
        using var updates = new TrayUpdates(() => true, () => { }, _ => { });
        updates.Dispose();
        updates.Dispose();
        Console.WriteLine("PASS WinForms tray menu exit, update exit callback, repeated disposal");
    }

    static void TestUpdates()
    {
        var monday = new DateTime(2026, 12, 21);
        for (int i = 0; i < 7 * 24 * 60; i++)
        {
            var now = monday.AddMinutes(i);
            int minutes = now.Hour * 60 + now.Minute;
            int afternoon = i < 1440 ? 16 * 60 + 30 : 17 * 60 + 30;
            bool blocked = i < 5 * 1440 &&
                (minutes is >= 745 and < 770 || (minutes >= afternoon - 5 && minutes < afternoon + 20));
            Assert(TrayUpdates.ProtectedTime(now) == blocked, "protected update window " + now);
        }

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string pub = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var m = new ReleaseManifest("1.0.10", ReleaseManifest.Asset, 123456, new string('a', 64), "");
        m = m with { Signature = Convert.ToBase64String(key.SignData(m.SignedBytes(), HashAlgorithmName.SHA256)) };
        static byte[] Json(ReleaseManifest manifest) => JsonSerializer.SerializeToUtf8Bytes(manifest, JsonSerializerOptions.Web);
        Assert(ReleaseManifest.Parse(Json(m), pub).Number > new Version(1, 0, 9), "numeric versions");
        Assert(m.Download == "https://github.com/smhrd-ai-lab/dr-tray/releases/download/v1.0.10/DailyReflectionTray.exe",
            "download pinned to signed tag");
        void Reject(byte[] bad, string publicKey)
        {
            try { ReleaseManifest.Parse(bad, publicKey); }
            catch (Exception ex) when (ex is InvalidDataException or CryptographicException or JsonException or FormatException)
            { return; }
            throw new Exception("unexpected manifest accepted");
        }
        Reject(Json(m), ReleaseManifest.PublicKey);
        foreach (var bad in new[] {
            m with { File = "../other.exe" }, m with { Version = "1.0.10-rc.1" }, m with { Version = "1.0.11" },
            m with { Size = -1 }, m with { Size = m.Size + 1 }, m with { Sha256 = new string('f', 64) },
            m with { Signature = new string('!', 88) } }) Reject(Json(bad), pub);
        Reject(new byte[4097], pub);
        Reject("{}"u8.ToArray(), pub);
        Reject("{\"size\":8,\"size\":9}"u8.ToArray(), pub);
        Assert(TrayUpdates.ErrorText(new CryptographicException()).Contains("검증"), "reject message");
        Assert(TrayUpdates.ErrorText(new HttpRequestException()).Contains("GitHub"), "offline message");

        using var proc = System.Diagnostics.Process.GetCurrentProcess();
        using var signal = new ManualResetEvent(false);
        Assert(!UpdateInstaller.WaitReady(proc, signal, 80, default), "missing helper acknowledgement");
        signal.Set();
        Assert(UpdateInstaller.WaitReady(proc, signal, 100, default), "acknowledgement");
        Assert(!UpdateInstaller.WaitReady(proc, signal, 100, new CancellationToken(true)), "cancel wins");
        Console.WriteLine("PASS update schedule, numeric versions, signed metadata, tampering, helper readiness");
    }

    private sealed class StaticResponse(byte[] bytes) : HttpMessageHandler
    {
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert(++Requests == 1 && request.RequestUri?.AbsoluteUri == ReleaseManifest.Latest &&
                request.Headers.Authorization == null, "anonymous metadata only");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { RequestMessage = request, Content = new ByteArrayContent(bytes) });
        }
    }

    private static async Task VerifyRelease(string directory)
    {
        string manifestPath = Path.Combine(directory, "update.json");
        var m = ReleaseManifest.FromDisk(manifestPath);
        Assert(m.Number == ReleaseManifest.Installed, "release version");
        string exe = Path.Combine(directory, ReleaseManifest.Asset);
        m.VerifyFile(exe);
        var handler = new StaticResponse(File.ReadAllBytes(manifestPath));
        using var client = new HttpClient(handler);
        Assert(await new UpdateFeed(client, new UpdateFiles(exe)).Check(false, default) == null &&
            handler.Requests == 1, "same release does not fetch again");
        Console.WriteLine("PASS release signature, EXE version/length/SHA-256 and up-to-date check " + AppInfo.Version);
    }
}
