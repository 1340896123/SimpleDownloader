using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using SimpleDownloader;

internal static class Checks
{
    private static string root = "";
    private static readonly string temp = Path.Combine(Path.GetTempPath(), "simple-queue-check-" + Guid.NewGuid().ToString("N")[..8]);
    private static DownloadItem Item(string name, string url = "http://127.0.0.1/fixture") => new()
    { Name = name, Request = new(url, temp, "", FileName: name) };
    private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task Until(Func<bool> condition, string message, int seconds = 45)
    {
        var watch = Stopwatch.StartNew();
        while (!condition()) { if (watch.Elapsed.TotalSeconds > seconds) throw new Exception(message); await Task.Delay(80); }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--thunder-worker")) return ThunderDownload.RunWorker();
        root = Path.GetFullPath(args.FirstOrDefault(a => !a.StartsWith("--")) ?? Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Directory.CreateDirectory(temp);
        int result = 1;
        using var host = new Form { ShowInTaskbar = false, WindowState = FormWindowState.Minimized };
        host.Shown += async (_, _) =>
        {
            try
            {
                if (args.Contains("--updates-only")) await UpdateChecks.RunAsync(root, temp);
                else if (args.Contains("--updates-live")) await UpdateChecks.LiveAsync();
                else if (args.Contains("--cloudflare-tools")) await CloudflareChecks.RealToolsAsync(temp);
                else if (args.Contains("--cloudflare-only")) await CloudflareChecks.RunAsync(temp, root);
                else
                {
                    if (!args.Contains("--ui-only")) { await Scheduler(); await Persistence(); await NativeWorkers(); }
                    await Interface(); await CloudflareChecks.RunAsync(temp, root);
                    await UpdateChecks.RunAsync(root, temp);
                }
                Console.WriteLine("PASS: all queue and desktop checks"); result = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { host.Close(); }
        };
        Application.Run(host);
        return result;
    }

    private static async Task Scheduler()
    {
        var gates = new Dictionary<string, TaskCompletionSource>();
        var updates = new Dictionary<string, IProgress<ThunderProgress>>();
        int running = 0, maximum = 0;
        var queue = new DownloadQueue(async (request, progress, token) =>
        {
            int count = ++running; maximum = Math.Max(count, maximum);
            var gate = new TaskCompletionSource(); gates[request.FileName] = gate; updates[request.FileName] = progress;
            try { await gate.Task.WaitAsync(token); }
            finally { running--; }
        });
        queue.MaxParallel = 2;
        var a = Item("a" ); var b = Item("b"); var c = Item("c"); var d = Item("d");
        queue.AddRange(new[] { a, b, c, d });
        await Until(() => running == 2, "Two workers did not start");
        Assert(c.Status == DownloadStatus.Queued && d.Status == DownloadStatus.Queued, "Queue exceeded parallel limit");
        queue.MaxParallel = 1; gates["a"].SetResult();
        await Until(() => a.Status == DownloadStatus.Completed, "Completion not tracked");
        Assert(c.Status == DownloadStatus.Queued, "Lowered limit started another worker");
        queue.Pause(b); await Until(() => b.Status == DownloadStatus.Paused && c.Status == DownloadStatus.Running, "Pause did not free a slot");
        updates["b"].Report(new("late", Downloaded: 999)); await Task.Delay(100);
        Assert(b.Progress.Downloaded == 0, "Stale progress updated a paused item");
        queue.PauseAll(); await Until(() => running == 0, "Pause all left workers running");
        Assert(d.Status == DownloadStatus.Paused, "Pause all started a queued task");
        queue.MaxParallel = 3; queue.ResumeAll(); await Until(() => running == 3, "Raised limit did not start eligible tasks");
        gates["c"].SetException(new IOException("fixture failure"));
        await Until(() => c.Status == DownloadStatus.Failed, "Failure not recorded");
        queue.Resume(c); await Until(() => gates["c"].Task.IsCompleted == false, "Retry did not create a new execution");
        await queue.ShutdownAsync();
        Assert(maximum <= 3 && running == 0, "Shutdown or scheduling leaked a worker");
        var rejecting = new DownloadQueue();
        var first = Item("duplicate.bin"); first.Status = DownloadStatus.Paused;
        rejecting.AddRange(new[] { first });
        bool rejected = false;
        try { rejecting.AddRange(new[] { Item("duplicate.bin") }); } catch (ArgumentException) { rejected = true; }
        Assert(rejected && rejecting.Items.Count == 1, "Duplicate target accepted or partially enqueued");
        var synchronous = new DownloadQueue((_, _, _) => throw new IOException("sync failure"));
        synchronous.AddRange(new[] { Item("sync-a"), Item("sync-b") });
        await Until(() => synchronous.Items.All(i => i.Status == DownloadStatus.Failed), "Synchronous runner failure stalled queue");
        await synchronous.ShutdownAsync();
        Console.WriteLine("PASS: bounded parallelism, dynamic limits, pause/all, retry, stale updates, duplicate targets, sync failures, shutdown");
    }

    private static async Task Persistence()
    {
        string path = Path.Combine(temp, "history.json");
        var queue = new DownloadQueue();
        var item = Item("saved"); item.Status = DownloadStatus.Paused;
        item.Request = item.Request with { ProxyUrl = "https://example.workers.dev", ProxyToken = "private-fixture-token" };
        queue.AddRange(new[] { item }); queue.MaxParallel = 4;
        DownloadQueueStore.Save(path, queue);
        Assert(!File.ReadAllText(path).Contains("private-fixture-token"), "Proxy secret persisted as plaintext");
        var snapshot = DownloadQueueStore.Load(path);
        Assert(snapshot.MaxParallel == 4 && snapshot.Items[0].Request.ProxyToken == "private-fixture-token", "History or encrypted credential did not roundtrip");
        snapshot.Items[0].Status = DownloadStatus.Running;
        var restored = new DownloadQueue(); restored.Restore(snapshot.Items);
        Assert(restored.Items[0].Status == DownloadStatus.Paused && restored.Items[0].Id == item.Id, "Restart auto-started or lost identity");
        await restored.ShutdownAsync();
        Console.WriteLine("PASS: persistent history, stable identity, encrypted proxy snapshots, paused restart");
    }

    private static async Task NativeWorkers()
    {
        var info = new ProcessStartInfo("python") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add(Path.Combine(root, "checks", "http_fixture.py"));
        using var server = Process.Start(info)!;
        var queue = new DownloadQueue();
        try
        {
            string port = await server.StandardOutput.ReadLineAsync() ?? throw new Exception("HTTP fixture did not start");
            string url = "http://127.0.0.1:" + port;
            queue.MaxParallel = 2;
            var a = Item("native-a.bin", url + "/a"); var b = Item("native-b.bin", url + "/b"); var c = Item("native-c.bin", url + "/c");
            queue.AddRange(new[] { a, b, c });
            await Until(() => (a.Progress.Downloaded > 0 && b.Progress.Downloaded > 0) || queue.Items.Any(i => i.Status == DownloadStatus.Failed), "Native workers did not download concurrently", 60);
            Assert(queue.Items.All(i => i.Status != DownloadStatus.Failed), "Native worker startup failed: " + string.Join(" | ", queue.Items.Select(i => i.Error)));
            Assert(c.Status == DownloadStatus.Queued, "Third native worker exceeded parallel limit");
            bool conflictRejected = false;
            try
            {
                await ThunderDownload.RunAsync(a.Request with { EngineId = Guid.NewGuid().ToString("N")[..12] }, new Progress<ThunderProgress>(), CancellationToken.None);
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("相同文件")) { conflictRejected = true; }
            Assert(conflictRejected, "A separate worker accepted an overlapping target");
            queue.Pause(a);
            await Until(() => a.Status == DownloadStatus.Paused && c.Status == DownloadStatus.Running, "Native cancellation did not advance queue", 20);
            ulong before = b.Progress.Downloaded;
            await Until(() => b.Progress.Downloaded > before || b.Status == DownloadStatus.Completed, "Pausing a task stalled another task");
            queue.Resume(a);
            await Until(() => queue.Items.All(i => i.Status is DownloadStatus.Completed or DownloadStatus.Failed), "Native transfers did not finish", 100);
            Assert(queue.Items.All(i => i.Status == DownloadStatus.Completed), "Native failure: " + string.Join(" | ", queue.Items.Select(i => i.Error)));
            byte[] payload = Enumerable.Range(0, 8 * 1024 * 1024).Select(i => (byte)(i % 256)).ToArray();
            byte[] expected = SHA256.HashData(payload);
            foreach (var item in queue.Items) Assert(SHA256.HashData(File.ReadAllBytes(Path.Combine(temp, item.Request.FileName))).SequenceEqual(expected), "Native SHA-256 mismatch: " + item.Name);
            using var client = new HttpClient();
            using var metrics = JsonDocument.Parse(await client.GetStringAsync(url + "/metrics"));
            Assert(metrics.RootElement.GetProperty("maximum").GetInt32() >= 2, "Server did not observe concurrent file transfers");
            Console.WriteLine("PASS: 3 real SDK downloads, 2 parallel slots, conflicting writer rejected, independent cancellation, automatic queue advancement, resume, SHA-256");
        }
        finally { await queue.ShutdownAsync(); if (!server.HasExited) server.Kill(true); }
    }

    private static async Task Interface()
    {
        string path = Path.Combine(temp, "ui-history.json");
        using var form = new DownloadForm(path);
        form.Show(); await Task.Delay(500);
        // Exercise the real add dialog and its inline validation without starting downloads.
        IReadOnlyList<DownloadItem>? added = null;
        using var dialog = new NewDownloadForm(temp, items => added = items, Path.Combine(temp, "proxy.json"));
        dialog.Show(form); await Task.Delay(100);
        var source = Find<TextBox>(dialog, "下载来源");
        source.Text = "http://127.0.0.1/one.bin\r\nhttp://127.0.0.1/two.bin";
        Assert(!Find<TextBox>(dialog, "文件名").Enabled, "Batch filename input was enabled");
        source.Text = "magnet:?xt=urn:btih:3f00a7da8083edf2ea01a8b50e324642b32c2be4";
        Assert(!Find<TextBox>(dialog, "文件名").Enabled, "BT filename input was enabled");
        Find<CheckBox>(dialog, "使用 Cloudflare 代理").Checked = false;
        source.Text = "bad-value"; Find<Button>(dialog, "添加下载").PerformClick();
        Assert(added is null && dialog.Visible, "Invalid source was accepted");
        source.Text = "http://127.0.0.1/one.bin\r\nhttp://127.0.0.1/two.bin";
        Find<Button>(dialog, "添加下载").PerformClick();
        Assert(added?.Count == 2, "Batch UI did not add both tasks");
        var queue = (DownloadQueue)typeof(DownloadForm).GetField("queue", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        var states = new[] { DownloadStatus.Paused, DownloadStatus.Completed, DownloadStatus.Failed, DownloadStatus.Paused };
        var names = new[] { "Windows_11_Installation.iso", "项目资料与设计文件.zip", "ubuntu-24.04-desktop-amd64.iso", "产品演示视频.mp4" };
        for (int i = 0; i < states.Length; i++)
        {
            var item = Item(names[i]); item.Status = states[i]; item.Error = i == 2 ? "服务器暂时不可用，可以重试。" : "";
            item.Progress = new(states[i] == DownloadStatus.Completed ? "下载完成" : "已暂停，可继续下载", Downloaded: states[i] == DownloadStatus.Completed ? 250000000UL : (ulong)(i + 1) * 12345678, Total: 250000000, P2PBytes: 16384, OtherBytes: 65536);
            queue.AddRange(new[] { item });
        }
        await Task.Delay(400);
        var list = Find<ListView>(form, "下载列表");
        Assert(list.Items.Count == 4, "Task list did not render");
        list.Items[2].Selected = true; await Task.Delay(100);
        Assert(Find<Button>(form, "继续下载").Text == "重试下载", "Failure retry action missing");
        Find<TextBox>(form, "搜索下载任务").Text = "设计"; await Task.Delay(100);
        Assert(list.Items.Count == 1, "Search did not filter the list");
        Find<TextBox>(form, "搜索下载任务").Clear(); await Task.Delay(100);
        Find<Button>(form, "已完成").PerformClick(); await Task.Delay(100);
        Assert(list.Items.Count == 1 && ((DownloadItem)list.Items[0].Tag!).Status == DownloadStatus.Completed, "Completed filter failed");
        Find<Button>(form, "全部任务").PerformClick(); await Task.Delay(100);
        string screenshots = Path.Combine(root, "obj", "ui-review"); Directory.CreateDirectory(screenshots);
        using (var bitmap = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height)); bitmap.Save(Path.Combine(screenshots, "downloads.png")); }
        form.ClientSize = new Size(984, 691); await Task.Delay(150);
        Assert(list.Width >= 660 && list.Height > 150, "Minimum-size list is unusable");
        Assert(list.Columns.Cast<ColumnHeader>().Sum(c => c.Width) <= list.ClientSize.Width, "Minimum-size list overflows horizontally");
        using (var bitmap = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height)); bitmap.Save(Path.Combine(screenshots, "downloads-compact.png")); }
        form.Close(); await Task.Delay(500);
        Assert(File.Exists(path), "Closing window did not save history");
        Console.WriteLine("PASS: batch form, validation, BT filename state, task list, retry button, search, filters, compact layout, UI snapshots, graceful close");
    }

    private static T Find<T>(Control root, string name) where T : Control =>
        Descendants(root).OfType<T>().First(c => c.AccessibleName == name);
    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control control in root.Controls) { yield return control; foreach (var child in Descendants(control)) yield return child; }
    }
}
