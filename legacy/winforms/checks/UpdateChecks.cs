using System.Net;
using System.Text;
using System.Text.Json;
using SimpleDownloader;

internal static class UpdateChecks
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
        await InterfaceAsync(root, temporary, newer);
        await LiveAsync();
        Console.WriteLine("PASS: update numeric versions, same/older versions, manifest validation, redirects, size bound, network errors, timeout, cancellation, real forms and live HTTPS feed");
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

    private static async Task InterfaceAsync(string root, string temporary, UpdateResult newer)
    {
        string screenshots = Path.Combine(root, "obj", "ui-review"); Directory.CreateDirectory(screenshots);
        using (var main = new DownloadForm(Path.Combine(temporary, "update-ui.json")))
        {
            main.Show(); await Task.Delay(120);
            var entry = Find<Button>(main, "检查更新");
            Assert(entry.Visible && entry.Bounds.Right <= entry.Parent!.ClientSize.Width, "Update entry missing/overflow");
            Snapshot(main, Path.Combine(screenshots, "updates-sidebar.png")); main.Close(); await Task.Delay(150);
        }
        var gate = new TaskCompletionSource<UpdateResult>(); Uri? opened = null; int checks = 0;
        using (var form = new UpdateForm(_ => { checks++; return gate.Task; }, uri => opened = uri))
        {
            form.Show(); await Task.Delay(70);
            Assert(!Find<Button>(form, "重新检查").Enabled && Find<Label>(form, "更新状态").Text.Contains("正在"), "No check busy feedback");
            Assert(checks == 1, "Duplicate initial update request");
            gate.SetResult(newer); await Task.Delay(70);
            Assert(Find<Label>(form, "更新状态").Text.Contains("1.0.10") && Find<Button>(form, "在浏览器中下载").Visible, "Available update missing");
            Assert(opened is null, "Download/browser opened without user action");
            Find<Button>(form, "在浏览器中下载").PerformClick();
            Assert(opened == newer.Release.DownloadUrl, "Download does not use validated URL");
            Snapshot(form, Path.Combine(screenshots, "updates-available.png"));
            form.Close();
        }
        int attempts = 0;
        using (var retry = new UpdateForm(_ => ++attempts == 1 ? Task.FromException<UpdateResult>(new HttpRequestException("offline")) : Task.FromResult(newer with { CurrentVersion = new(1, 0, 10) })))
        {
            retry.Show(); await Task.Delay(70);
            Assert(Find<Label>(retry, "更新状态").Text.Contains("无法") && !Find<Button>(retry, "在浏览器中下载").Visible, "Failure exposes download or hides error");
            Snapshot(retry, Path.Combine(screenshots, "updates-error.png"));
            Find<Button>(retry, "重新检查").PerformClick(); await Task.Delay(70);
            Assert(attempts == 2 && Find<Label>(retry, "更新状态").Text == "已是最新版本", "Retry/current state failed");
            Snapshot(retry, Path.Combine(screenshots, "updates-current.png")); retry.Close();
        }
        bool cancellationObserved = false;
        using var closing = new UpdateForm(async ct =>
        { try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { cancellationObserved = true; throw; } return newer; });
        closing.Show(); await Task.Delay(40); closing.Close(); await Task.Delay(60);
        Assert(cancellationObserved, "Closing update dialog did not cancel network work");
        // Even a misbehaving transport that completes after cancellation cannot
        // touch disposed controls or open an installer/browser.
        var late = new TaskCompletionSource<UpdateResult>();
        using var disposed = new UpdateForm(_ => late.Task, _ => throw new Exception("Late update opened a browser"));
        disposed.Show(); await Task.Delay(30); disposed.Close(); disposed.Dispose();
        late.SetResult(newer); await Task.Delay(50);
    }

    private static T Find<T>(Control root, string name) where T : Control => Controls(root).OfType<T>().First(c => c.AccessibleName == name);
    private static IEnumerable<Control> Controls(Control root)
    { foreach (Control control in root.Controls) { yield return control; foreach (var child in Controls(control)) yield return child; } }
    private static void Snapshot(Form form, string path)
    { using var bitmap = new Bitmap(form.Width, form.Height); form.DrawToBitmap(bitmap, new(0, 0, form.Width, form.Height)); bitmap.Save(path); }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> run) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => run(request, cancellationToken); }
}
