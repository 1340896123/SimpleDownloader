using System.Diagnostics;
using System.Text.Json;

namespace SimpleDownloader;

internal sealed record ThunderProgress(string Stage, ulong Downloaded = 0, ulong Total = 0, ulong Speed = 0,
    uint Peers = 0, string? Name = null, bool Completed = false, ulong? P2PBytes = null, ulong? OtherBytes = null, ulong P2PSpeed = 0);
internal sealed record ThunderRequest(string Source, string Directory, string CancelEvent, int ParentProcessId = 0,
    string FileName = "", string ProxyUrl = "", string ProxyToken = "", string EngineId = "", bool RestartExisting = false);

// SDK counters arrive in batches, so a single 500 ms interval is not a useful rate.
// Keep a short rolling history: duplicate counters smooth out, while a real stall
// drains the window and reaches zero instead of retaining the last nonzero speed.
internal sealed class DownloadSpeedSampler
{
    internal const double WindowSeconds = 3;
    private readonly LinkedList<(double Time, ulong Bytes)> samples = new();

    public ulong Sample(ulong? bytes, double now)
    {
        if (bytes is null)
        {
            samples.Clear();
            return 0;
        }
        if (samples.Last is { } last && (bytes.Value < last.Value.Bytes || now <= last.Value.Time))
            samples.Clear();
        samples.AddLast((now, bytes.Value));
        // Retain the last sample at/before the boundary so irregular polling does
        // not discard a partially overlapping interval or inflate the rate.
        while (samples.First!.Next is { } next && next.Value.Time <= now - WindowSeconds)
            samples.RemoveFirst();
        var baseline = samples.First!.Value;
        return now > baseline.Time ? (ulong)((bytes.Value - baseline.Bytes) / (now - baseline.Time)) : 0;
    }
}

internal static class ThunderDownload
{
    internal static string EngineDirectory(string engineId)
    {
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimpleDownloader", "ThunderBt");
        if (engineId.Length == 0) return directory;
        if (engineId.Length != 12 || !engineId.All(Uri.IsHexDigit)) throw new ArgumentException("任务标识无效。");
        return Path.Combine(directory, engineId);
    }

    internal static string TorrentCachePath(string hash, string engineId)
        => Path.Combine(EngineDirectory(engineId), "Torrents", hash + ".torrent");

    public static async Task RunAsync(ThunderRequest request, IProgress<ThunderProgress> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string eventName = @"Local\SimpleDownloader-" + Guid.NewGuid().ToString("N");
        using var cancelEvent = new EventWaitHandle(false, EventResetMode.ManualReset, eventName);
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new System.Text.UTF8Encoding(false), StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, typeof(ThunderDownload).Assembly.GetName().Name + ".dll"));
        info.ArgumentList.Add("--thunder-worker");
        using var child = Process.Start(info) ?? throw new InvalidOperationException("无法启动迅雷 BT 引擎进程。");
        using var watchdogStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var watchdog = Task.Run(async () =>
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, watchdogStop.Token); }
            catch (OperationCanceledException)
            {
                if (!cancellationToken.IsCancellationRequested || child.HasExited) return;
                var exited = child.WaitForExitAsync();
                if (await Task.WhenAny(exited, Task.Delay(TimeSpan.FromSeconds(10))) != exited && !child.HasExited)
                    child.Kill(entireProcessTree: true);
            }
        });
        try
        {
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request with { CancelEvent = eventName, ParentProcessId = Environment.ProcessId }));
            child.StandardInput.Close();
            var errors = child.StandardError.ReadToEndAsync();
            bool completed = false;
            using var registration = cancellationToken.Register(() => cancelEvent.Set());
            while (await child.StandardOutput.ReadLineAsync() is string line)
            {
                var update = JsonSerializer.Deserialize<ThunderProgress>(line)
                    ?? throw new InvalidDataException("迅雷引擎返回了无效的进度。");
                completed |= update.Completed;
                if (!cancellationToken.IsCancellationRequested) progress.Report(update);
            }
            await child.WaitForExitAsync();
            string error = (await errors).Trim();
            cancellationToken.ThrowIfCancellationRequested();
            if (child.ExitCode != 0 || !completed)
                throw new InvalidOperationException(error.Length > 0 ? error : $"迅雷引擎异常退出（{child.ExitCode}）。");
        }
        finally
        {
            if (!child.HasExited)
            {
                cancelEvent.Set();
                await Task.WhenAny(child.WaitForExitAsync(), Task.Delay(TimeSpan.FromSeconds(10)));
                if (!child.HasExited) child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync();
            }
            watchdogStop.Cancel();
            await watchdog;
        }
    }

    internal static int RunWorker()
    {
        // A published WinExe has no attached console. Set encodings on the redirected
        // streams directly; Console.InputEncoding would call SetConsoleCP and fail.
        var utf8 = new System.Text.UTF8Encoding(false);
        Console.SetIn(new StreamReader(Console.OpenStandardInput(), utf8));
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
        Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
        try
        {
            var request = JsonSerializer.Deserialize<ThunderRequest>(Console.ReadLine() ?? "")
                ?? throw new ArgumentException("缺少下载参数。");
            using var cancellation = EventWaitHandle.OpenExisting(request.CancelEvent);
            if (request.ParentProcessId != 0)
            {
                var parent = Process.GetProcessById(request.ParentProcessId);
                _ = Task.Run(async () => { await parent.WaitForExitAsync(); Environment.Exit(2); });
            }
            void CheckCancellation() { if (cancellation.WaitOne(0)) throw new OperationCanceledException(); }
            void Wait() { if (cancellation.WaitOne(500)) throw new OperationCanceledException(); }
            void Report(ThunderProgress update) { Console.WriteLine(JsonSerializer.Serialize(update)); Console.Out.Flush(); }
            string directory = Path.GetFullPath(request.Directory);
            var source = DownloadSource.Parse(request.Source, request.FileName);
            Directory.CreateDirectory(directory);
            string config = EngineDirectory(request.EngineId);
            string torrent = source.Value;
            string? hash = null;
            if (source.IsMagnet)
            {
                hash = TorrentManifest.MagnetHash(source.Value);
                torrent = TorrentCachePath(hash, request.EngineId);
                Directory.CreateDirectory(Path.GetDirectoryName(torrent)!);
            }
            CheckCancellation();
            Report(new("初始化迅雷引擎"));
            using var sdk = new ThunderNativeSdk(Path.Combine(AppContext.BaseDirectory, "engine", "thunder"), config);
            CheckCancellation();
            TorrentManifest? manifest = null;
            if (hash is not null)
            {
                if (File.Exists(torrent))
                {
                    try { manifest = TorrentManifest.Read(torrent, directory, hash); }
                    catch (Exception ex) when (ex is InvalidDataException or BencodeNET.Exceptions.BencodeException)
                    { File.Delete(torrent); }
                }
                if (manifest is null)
                {
                    uint metadataTask = sdk.CreateMagnetTask(source.Value, torrent);
                    try
                    {
                        sdk.Start(metadataTask);
                        var timer = Stopwatch.StartNew();
                        while (manifest is null)
                        {
                            CheckCancellation();
                            var state = sdk.GetInfo(metadataTask);
                            Report(new($"正在解析磁力链接（{(int)timer.Elapsed.TotalSeconds} 秒）"));
                            if (state.State == 8) throw new InvalidOperationException($"磁力解析失败（{state.Error}）。");
                            if (state.State == 7 && File.Exists(torrent)) manifest = TorrentManifest.Read(torrent, directory, hash);
                            if (timer.Elapsed > TimeSpan.FromMinutes(3)) throw new TimeoutException("磁力解析超时，请稍后重试或使用种子文件。");
                            if (manifest is null) Wait();
                        }
                    }
                    finally { sdk.Release(metadataTask); }
                }
            }
            if (source.IsBt) manifest ??= TorrentManifest.Read(torrent, directory);
            CheckCancellation();
            string name = manifest?.Name ?? source.FileName;
            ulong total = manifest?.TotalSize ?? 0;
            // Named Windows mutexes prevent two workers (including separate app instances)
            // from writing the same target. BT paths are known after metadata resolution.
            using var targets = new TargetFileLocks(manifest?.Files ?? DownloadConflicts.TargetPaths(Path.Combine(directory, name)));
            Report(new(source.IsBt ? "种子解析完成，正在连接节点" : "正在连接下载资源", Total: total, Name: name));
            uint task;
            if (source.IsBt) task = sdk.CreateBtTask(torrent, directory);
            else
            {
                string target = Path.Combine(directory, name);
                if (target.Length > 240) throw new ArgumentException("保存路径过长，请选择较短的目录。");
                if (request.RestartExisting)
                {
                    CheckCancellation();
                    // Only a deliberately confirmed restart reaches this branch,
                    // under the same locks used for writing the file and sidecars.
                    foreach (string path in DownloadConflicts.TargetPaths(target))
                        if (Directory.Exists(path)) throw new IOException("目标位置存在同名文件夹，请更换文件名或目录。");
                    foreach (string path in DownloadConflicts.TargetPaths(target)) File.Delete(path);
                }
                if (File.Exists(target)) throw new IOException("目标文件已存在，请更换文件名或目录。");
                string url = source.Value;
                if (request.ProxyUrl.Length > 0)
                {
                    if (!source.IsHttp) throw new ArgumentException("Cloudflare 代理仅支持 HTTP/HTTPS。");
                    if (new Uri(source.Value).UserInfo.Length != 0) throw new ArgumentException("Cloudflare 代理不支持包含用户名密码的链接，请使用直接下载。");
                    if (!Uri.TryCreate(request.ProxyUrl, UriKind.Absolute, out var endpoint) || endpoint.Scheme != "https" || endpoint.AbsolutePath != "/" || endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
                        throw new ArgumentException("请输入 Worker 的 HTTPS 根地址。");
                    if (request.ProxyToken.Length == 0 || request.ProxyToken.Any(c => c < 33 || c > 126)) throw new ArgumentException("代理访问口令无效。");
                    url = new Uri(endpoint, "/download?url=" + Uri.EscapeDataString(source.Value)).AbsoluteUri;
                }
                task = sdk.CreateFileTask(url, directory, name);
            }
            try
            {
                if (!source.IsBt && request.ProxyUrl.Length > 0) sdk.SetProxySource(task, source.Value, request.ProxyToken);
                sdk.Start(task);
                var timer = Stopwatch.StartNew();
                var speedSampler = new DownloadSpeedSampler();
                var p2pSpeedSampler = new DownloadSpeedSampler();
                while (true)
                {
                    CheckCancellation();
                    var state = sdk.GetInfo(task);
                    var traffic = sdk.GetTraffic(task);
                    double now = timer.Elapsed.TotalSeconds;
                    bool downloading = state.State == 3;
                    ulong speed = speedSampler.Sample(downloading ? state.Downloaded : null, now);
                    ulong p2pSpeed = p2pSpeedSampler.Sample(downloading ? traffic?.P2P : null, now);
                    bool completed = state.State == 7;
                    if (state.State == 8) throw new InvalidOperationException($"迅雷下载失败（{state.Error}）。");
                    if (state.State == 5) throw new InvalidOperationException("迅雷任务已停止，请重新开始以续传。");
                    if (state.Total > 0) total = state.Total;
                    Report(new(completed ? "下载完成" : state.Peers == 0 ? "正在查找下载资源" : "正在下载",
                        state.Downloaded, total, speed, state.Peers, name, completed, traffic?.P2P, traffic?.Other, p2pSpeed));
                    if (completed) break;
                    Wait();
                }
            }
            finally { sdk.Release(task); }
            return 0;
        }
        catch (OperationCanceledException) { return 2; }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    internal sealed class TargetFileLocks : IDisposable
    {
        private readonly List<Mutex> locks = new();
        public TargetFileLocks(IEnumerable<string> paths)
        {
            try
            {
                foreach (string path in paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
                {
                    string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
                    var mutex = new Mutex(false, @"Local\SimpleDownloader-Target-" + hash);
                    bool acquired;
                    try { acquired = mutex.WaitOne(0); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired) { mutex.Dispose(); throw new IOException("另一个任务正在写入相同文件，请暂停原任务或选择其他目录。"); }
                    locks.Add(mutex);
                }
            }
            catch { Dispose(); throw; }
        }
        public void Dispose() { foreach (var mutex in locks) { mutex.ReleaseMutex(); mutex.Dispose(); } locks.Clear(); }
    }
}
