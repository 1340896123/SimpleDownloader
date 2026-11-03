using System.Net;
using System.Text;
using System.Text.Json;
using SimpleDownloader;

internal static class BackendUpdateChecks
{
    private static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
    private static string Feed(string version = "1.0.10", string? url = null) => JsonSerializer.Serialize(new
    {
        version, releaseDate = "2026-11-03", releaseNotes = new[] { "新增检查更新，可查看官网最新版本与说明。" },
        downloadUrl = url ?? $"https://sdown.123756.xyz/downloads/SimpleDownloader-Setup-{version}-win-x64.exe",
        sha256 = new string('a', 64), sizeBytes = 52800000, architecture = "x64", minimumWindowsVersion = "10"
    });
    private static HttpClient Http(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> run) => new(new Handler(run));
    private static HttpResponseMessage Response(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    private static async Task Fails<T>(Func<Task> action, string message) where T : Exception
    { try { await action(); } catch (T) { return; } throw new Exception(message); }

    public static async Task RunAsync(string root, string temporary)
    {
        using var valid = Http((request, _) =>
        {
            Assert(request.RequestUri == UpdateClient.FeedUrl && request.Headers.CacheControl?.NoCache == true, "Wrong update endpoint/cache policy");
            return Task.FromResult(Response(Feed()));
        });
        var newer = await new UpdateClient(valid, new(1, 0, 9)).CheckAsync(CancellationToken.None);
        Assert(newer.IsNewer && newer.Release.Version == new Version(1, 0, 10), "Numeric version ordering failed");
        Assert(!(await new UpdateClient(valid, new(1, 0, 10)).CheckAsync(CancellationToken.None)).IsNewer, "Same version triggers update");
        Assert(!(await new UpdateClient(valid, new(1, 1, 0)).CheckAsync(CancellationToken.None)).IsNewer, "Downgrade was offered");
        foreach (var bad in new[] {
            "{}", "[]", "null", "bad json", Feed("1.0.10", "http://sdown.123756.xyz/downloads/setup.exe"),
            Feed("1.0.10", "https://evil.example/setup.exe"), Feed("1.0.10", "https://sdown.123756.xyz@evil.example/setup.exe"),
            Feed("1.0.10", "https://sdown.123756.xyz/downloads/../setup.exe"), Feed("1.0.10", "https://sdown.123756.xyz/downloads/SimpleDownloader-Setup-1.0.10-win-x64.exe?redirect=evil"),
            Feed("1.0.10-beta"), Feed("01.0.10"), Feed().Replace(new string('a', 64), "invalid"),
            Feed().Replace("\"x64\"", "\"arm64\""), Feed().Replace("52800000", "-1"),
            Feed().Replace("2026-11-03", "2026-99-99"), Feed().Replace(JsonSerializer.Serialize("新增检查更新，可查看官网最新版本与说明。"), JsonSerializer.Serialize(new string('x', 501))), new string(' ', 65537)
        }) await Fails<InvalidDataException>(() => Task.Run(() => UpdateClient.Parse(Encoding.UTF8.GetBytes(bad))), "Invalid update manifest was accepted: " + bad[..Math.Min(80, bad.Length)]);
        using var redirect = Http((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new("https://evil.example") } }));
        await Fails<HttpRequestException>(() => new UpdateClient(redirect).CheckAsync(CancellationToken.None), "Redirect accepted");
        using var offline = Http((_, _) => throw new HttpRequestException("fixture offline"));
        await Fails<HttpRequestException>(() => new UpdateClient(offline).CheckAsync(CancellationToken.None), "Network failure ignored");
        using var slow = Http(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return Response(Feed()); });
        await Fails<TimeoutException>(() => new UpdateClient(slow, timeout: TimeSpan.FromMilliseconds(40)).CheckAsync(CancellationToken.None), "Timeout not handled");
        using var cts = new CancellationTokenSource();
        var cancelled = new UpdateClient(slow).CheckAsync(cts.Token); cts.Cancel();
        await Fails<OperationCanceledException>(() => cancelled, "Cancellation ignored");
        using var oversized = Http((_, _) => Task.FromResult(Response(new string(' ', 65537))));
        await Fails<InvalidDataException>(() => new UpdateClient(oversized).CheckAsync(CancellationToken.None), "Oversized HTTP feed accepted");
        Console.WriteLine("PASS: update numeric versions, same/older versions, manifest validation, redirects, size bound, network errors, timeout, cancellation");
    }

    public static async Task LiveAsync()
    {
        var current = await new UpdateClient().CheckAsync(CancellationToken.None);
        var old = await new UpdateClient(current: new(1, 0, 0)).CheckAsync(CancellationToken.None);
        Assert(current.Release.Version == old.Release.Version, "Live feed changed between requests");
        Console.WriteLine($"PASS: live HTTPS feed v{current.Release.Version}, current v{current.CurrentVersion} newer={current.IsNewer}; simulated v1.0.0 newer={old.IsNewer}");
        if (current.Release.Version == UpdateClient.CurrentVersion)
            Assert(!current.IsNewer && old.IsNewer, "Published 1.0.1 does not satisfy current/old client checks");
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> run) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => run(request, cancellationToken); }
}
