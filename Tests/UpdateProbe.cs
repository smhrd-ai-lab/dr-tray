// Built ONLY by Test-Upgrade.ps1, in an isolated directory with a disposable key.
// Models the tray process without touching real user state, the registry, audio or Chrome.
using DailyReflectionTray;
using System.Net;

internal static class Probe
{
    private static readonly UpdateFiles Files = new(Environment.ProcessPath!);
    private static readonly string Root = Path.GetDirectoryName(Files.App)!;
    private static string Scenario => File.ReadAllText(Path.Combine(Root, "case.txt"));

    private static void Result(string result) =>
        File.WriteAllText(Path.Combine(Root, "result.txt"), AppInfo.Version + " " + result);

    private sealed class FakeGitHub : HttpMessageHandler
    {
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            var url = request.RequestUri!.AbsoluteUri;
            var name = url switch
            {
                ReleaseManifest.Latest => "update.json",
                ReleaseManifest.Releases + "download/v1.0.5/DailyReflectionTray.exe" => ReleaseManifest.Asset,
                _ => throw new Exception("Unexpected asset")
            };
            var data = File.ReadAllBytes(Path.Combine(Root, "..", "new", name));
            if (name == ReleaseManifest.Asset && Scenario == "corrupt") data[^1] ^= 1;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { RequestMessage = request, Content = new ByteArrayContent(data) });
        }
    }

    static async Task<int> Main(string[] args)
    {
        if (args is ["--update", var parent, var id])
            return UpdateInstaller.Run(int.Parse(parent), Guid.Parse(id));
        if (args is ["--updated", var key])
        {
            if (Scenario == "rollback") return 99;
            using var started = EventWaitHandle.OpenExisting(UpdateInstaller.EventName(Guid.Parse(key), "started"));
            started.Set();
            await Task.Delay(1200);
            Result("updated");
            return 0;
        }
        var handler = new FakeGitHub();
        using var client = new HttpClient(handler);
        var feed = new UpdateFeed(client, Files);
        if (args is ["--restored"])
        {
            if (await feed.Check(false, default) != null || handler.Requests != 1) return 16;
            Result("restored");
            return 0;
        }
        try
        {
            if (await feed.Check(false, default) == null || handler.Requests != 2) return 17;
            if (Scenario == "tamper") File.AppendAllText(Files.Package, "changed");
            if (Scenario == "blocked") Directory.CreateDirectory(Files.Worker);
            if (await UpdateInstaller.HandOff(Files, () => Scenario != "busy", default)) return 0;
            Result("deferred");
        }
        catch (InvalidDataException) when (Scenario == "corrupt") { Result("rejected"); }
        catch (IOException) when (Scenario == "tamper") { Result("kept running"); }
        catch (UnauthorizedAccessException) when (Scenario == "blocked") { Result("kept running"); }
        return 0;
    }
}
