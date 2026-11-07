using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using SimpleDownloader;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]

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

    private static int Main(string[] args)
    {
        if (args.Contains("--thunder-worker")) return ThunderDownload.RunWorker();
        root = Path.GetFullPath(args.FirstOrDefault(a => !a.StartsWith("--")) ?? ".");
        Directory.CreateDirectory(temp);
        return BackendContext.Run(async () =>
        {
            if (args.Contains("--updates-live")) { await BackendUpdateChecks.LiveAsync(); return; }
            if (args.Contains("--cloudflare-tools")) { await BackendCloudflareChecks.RealToolsAsync(temp); return; }
            SpeedSampling();
            await Scheduler(); await Persistence();
            await BackendConflictChecks.RunAsync(temp);
            await BackendCloudflareChecks.RunAsync(temp, root);
            await BackendUpdateChecks.RunAsync(root, temp);
            if (!args.Contains("--no-downloads")) { await NativeWorkers(); await BackendConflictChecks.NativeAsync(temp, root); }
            Console.WriteLine("PASS: all .NET backend checks (no WinForms)");
        });
    }

    private static void SpeedSampling()
    {
        var speed = new DownloadSpeedSampler();
        const ulong resumedBytes = 1_000_000;
        Assert(speed.Sample(resumedBytes, 0) == 0, "Resumed bytes were counted as newly downloaded");
        // The engine publishes a new counter once a second; the worker polls twice.
        // Every second poll used to alternate between a spike and zero.
        for (int poll = 1; poll <= 20; poll++)
        {
            ulong rate = speed.Sample(resumedBytes + (ulong)(poll / 2) * 2000, poll * .5);
            Assert(poll == 1 ? rate == 0 : rate > 0, "Batched SDK progress produced a zero-speed flash");
            if (poll % 2 == 0) Assert(rate == 2000, "Rate did not use bytes per elapsed second");
        }
        for (double now = 10.5; now < 13; now += .5)
            Assert(speed.Sample(resumedBytes + 20_000, now) > 0, "A short counter gap discarded recent traffic");
        Assert(speed.Sample(resumedBytes + 20_000, 13) == 0, "A real stall retained stale speed beyond the window");
        Assert(speed.Sample(resumedBytes + 23_000, 13.5) == 1000, "Restarted traffic used a lifetime average");

        var irregular = new DownloadSpeedSampler();
        irregular.Sample(0, 0);
        foreach (double now in new[] { .7, 2.2, 3.4, 4.8 })
            Assert(Math.Abs((double)irregular.Sample((ulong)(now * 1000), now) - 1000) <= 1,
                "Irregular polling inflated or suppressed the measured rate");
        Assert(irregular.Sample(4800, 20) == 0, "A long polling gap kept stale traffic alive");

        var total = new DownloadSpeedSampler();
        var p2p = new DownloadSpeedSampler();
        total.Sample(1000, 0); total.Sample(2000, 1);
        Assert(p2p.Sample(null, 0) == 0 && p2p.Sample(50_000, 1) == 0,
            "Late P2P statistics counted its preexisting total as current traffic");
        Assert(total.Sample(3000, 2) == 1000 && p2p.Sample(50_200, 2) == 200,
            "Total and P2P rates did not use independent baselines");
        Assert(p2p.Sample(null, 3) == 0 && p2p.Sample(80_000, 4) == 0 && p2p.Sample(80_100, 5) == 100,
            "Missing P2P statistics produced a spike when the counter returned");
        Assert(p2p.Sample(10, 6) == 0 && p2p.Sample(110, 7) == 100,
            "A counter rollback underflowed or retained an old baseline");
        Assert(p2p.Sample(null, 7.5) == 0 && p2p.Sample(9000, 8) == 0,
            "Reset/terminal state retained speed or reused a previous run's baseline");
        Assert(p2p.Sample(9010, 8) == 0 && p2p.Sample(9060, 8.5) == 100,
            "Equal timestamps produced an invalid speed");
        Console.WriteLine("PASS: batched speed samples, resumed baseline, bounded stall decay, irregular polls, independent P2P, missing statistics, counter reset");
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
            conflictRejected = false;
            try
            {
                await ThunderDownload.RunAsync(a.Request with { FileName = a.Request.FileName + ".xltd", RestartExisting = true,
                    EngineId = Guid.NewGuid().ToString("N")[..12] }, new Progress<ThunderProgress>(), CancellationToken.None);
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("相同文件")) { conflictRejected = true; }
            Assert(conflictRejected, "A separate restart worker could overwrite an active SDK sidecar");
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

}
