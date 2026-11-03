using System.Security.Cryptography;
using StreamJsonRpc;

namespace SimpleDownloader;

internal sealed record AddDownloadsOptions(string[] Sources, string Directory, string FileName = "", bool UseProxy = false, string ProxyUrl = "", string ProxyToken = "");
internal sealed record DownloadView(Guid Id, string Name, string Source, string Directory, DownloadStatus Status,
    string StatusText, double Percent, ThunderProgress Progress, string Error, DateTime AddedAt);
internal sealed record QueueView(int MaxParallel, IReadOnlyList<DownloadView> Items, string Warning, string Version, string DefaultDirectory);

internal sealed class DownloadService : IDisposable
{
    private readonly DownloadQueue queue;
    private readonly string historyPath, proxyPath;
    private readonly JsonRpc? rpc;
    private readonly CancellationToken lifetime;
    private readonly bool allowLegacyProxy;
    private readonly CancellationTokenSource saves = new();
    private readonly Task saveLoop;
    private readonly HashSet<Task> operations = new();
    private bool dirty, saveBlocked, closing;
    private string warning = "";

    internal DownloadService(string dataDirectory, JsonRpc? rpc, CancellationToken lifetime,
        Func<ThunderRequest, IProgress<ThunderProgress>, CancellationToken, Task>? runner = null, string? proxyPath = null)
    {
        this.rpc = rpc; this.lifetime = lifetime;
        historyPath = Path.Combine(dataDirectory, "downloads.json");
        this.proxyPath = proxyPath ?? Path.Combine(AppContext.BaseDirectory, "proxy.json");
        allowLegacyProxy = proxyPath is null;
        queue = new DownloadQueue(runner);
        if (File.Exists(historyPath))
        {
            try { var saved = DownloadQueueStore.Load(historyPath); queue.Restore(saved.Items); queue.MaxParallel = saved.MaxParallel; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or CryptographicException or FormatException or InvalidDataException or ArgumentException)
            { warning = "下载列表读取失败，已保留原文件：" + ex.Message; saveBlocked = true; }
        }
        queue.Changed += () => dirty = true;
        saveLoop = SaveLoopAsync();
    }

    [JsonRpcMethod("downloads.list")]
    public QueueView GetState() => new(queue.MaxParallel, queue.Items.Select(item => new DownloadView(item.Id, item.Name,
        item.Request.Source, item.Request.Directory, item.Status, item.StatusText, item.Percent, item.Progress, item.Error, item.AddedAt)).ToArray(),
        warning, UpdateClient.CurrentVersion.ToString(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));

    [JsonRpcMethod("downloads.add")]
    public QueueView Add(AddDownloadsOptions options)
    {
        if (closing) throw new InvalidOperationException("正在关闭下载器。");
        if (saveBlocked) throw new InvalidOperationException("请先修复或备份损坏的下载列表，再重新打开程序。");
        if (options.Sources is null) throw new ArgumentException("请填写下载来源。");
        var sources = options.Sources.Select(s => s?.Trim() ?? "").Where(s => s.Length > 0).ToArray();
        if (sources.Length is < 1 or > 200) throw new ArgumentException("一次请添加 1–200 个下载来源。");
        if (string.IsNullOrWhiteSpace(options.Directory) || !Path.IsPathFullyQualified(options.Directory)) throw new ArgumentException("请选择完整的保存目录。");
        string directory = Path.GetFullPath(options.Directory.Trim());
        string proxyUrl = options.ProxyUrl?.Trim() ?? "", token = options.ProxyToken ?? "";
        var additions = new List<DownloadItem>();
        for (int index = 0; index < sources.Length; index++)
        {
            DownloadSource parsed;
            try { parsed = DownloadSource.Parse(sources[index], sources.Length == 1 ? options.FileName ?? "" : ""); }
            catch (ArgumentException ex) { throw new ArgumentException($"第 {index + 1} 行：{ex.Message}"); }
            bool proxy = options.UseProxy && parsed.IsHttp;
            if (proxy)
            {
                ValidateProxy(proxyUrl, token);
                if (new Uri(parsed.Value).UserInfo.Length > 0) throw new ArgumentException("代理不支持含用户名密码的链接。");
            }
            string name = parsed.IsTorrent ? TorrentManifest.Read(parsed.Value, directory).Name : parsed.IsMagnet ? MagnetName(parsed.Value) : parsed.FileName;
            additions.Add(new DownloadItem { Name = name, Request = new(parsed.Value, directory, "", FileName: parsed.FileName,
                ProxyUrl: proxy ? proxyUrl : "", ProxyToken: proxy ? token : "") });
        }
        queue.AddRange(additions);
        Save();
        try { ProxySettingsStore.Save(proxyPath, proxyUrl, token); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        { warning = "任务已添加，但代理设置未能保存：" + ex.Message; }
        return GetState();
    }

    [JsonRpcMethod("downloads.command")]
    public QueueView Command(string action, string id = "")
    {
        if (closing) throw new InvalidOperationException("正在关闭下载器。");
        switch (action)
        {
            case "pauseAll": queue.PauseAll(); break;
            case "resumeAll": queue.ResumeAll(); break;
            case "clearCompleted": queue.ClearCompleted(); break;
            case "pause": case "resume": case "remove":
                var item = queue.Items.FirstOrDefault(i => i.Id.ToString() == id) ?? throw new ArgumentException("任务已不存在。");
                if (action == "pause") queue.Pause(item);
                else if (action == "resume") queue.Resume(item);
                else if (item.IsActive) throw new InvalidOperationException("请先暂停任务，再移除记录。");
                else queue.Remove(item);
                break;
            default: throw new ArgumentException("不支持的任务操作。");
        }
        Save(); return GetState();
    }

    [JsonRpcMethod("downloads.parallel")]
    public QueueView SetParallel(int value)
    {
        if (value is < 1 or > 8) throw new ArgumentException("同时下载任务数应为 1–8。");
        queue.MaxParallel = value; Save(); return GetState();
    }

    [JsonRpcMethod("proxy.get")]
    public ProxyConnection GetProxy()
    {
        string legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimpleDownloader", "proxy.json");
        string path = File.Exists(proxyPath) || !allowLegacyProxy ? proxyPath : legacy;
        if (!File.Exists(path)) return new("", "", false);
        var saved = ProxySettingsStore.Load(path);
        return new(saved.Url, saved.Token);
    }

    [JsonRpcMethod("cloudflare.connect")]
    public Task<ProxyConnection> ConnectAsync(string url, string token, CancellationToken cancellationToken)
        => TrackAsync(ConnectCoreAsync(url, token, cancellationToken));

    private async Task<ProxyConnection> ConnectCoreAsync(string url, string token, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime);
        deadline.CancelAfter(TimeSpan.FromMinutes(10));
        ProxyConnection? result = null;
        if (!string.IsNullOrWhiteSpace(url) && !string.IsNullOrEmpty(token))
        {
            var entered = new ProxyConnection(url.Trim(), token);
            if (await CloudflareProxySetup.VerifyAsync(entered, deadline.Token)) result = entered;
        }
        result ??= await new CloudflareProxySetup().ConnectAsync(new Progress<string>(message =>
        {
            if (rpc is { IsDisposed: false }) _ = NotifyProgressAsync(message);
        }), async accounts =>
        {
            if (rpc is null) throw new InvalidOperationException("缺少账户选择界面。");
            string id = await rpc.InvokeWithCancellationAsync<string>("cloudflare.chooseAccount", new object[] { accounts }, deadline.Token);
            return accounts.FirstOrDefault(a => a.Id == id) ?? throw new ArgumentException("请选择有效的账户。");
        }, deadline.Token);
        ProxySettingsStore.Save(proxyPath, result.Url, result.Token);
        return result;
    }

    private async Task NotifyProgressAsync(string message)
    {
        try { await rpc!.NotifyWithParameterObjectAsync("cloudflare.progress", new { message }); }
        catch (Exception) when (lifetime.IsCancellationRequested || rpc!.IsDisposed) { }
    }

    [JsonRpcMethod("updates.check")]
    public Task<object> CheckUpdatesAsync(CancellationToken cancellationToken)
        => TrackAsync(CheckUpdatesCoreAsync(cancellationToken));

    private async Task<object> CheckUpdatesCoreAsync(CancellationToken cancellationToken)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime);
        var result = await new UpdateClient().CheckAsync(cancel.Token);
        return new { currentVersion = result.CurrentVersion.ToString(), result.IsNewer, version = result.Release.Version.ToString(),
            date = result.Release.Date.ToString("yyyy-MM-dd"), result.Release.Notes, downloadUrl = result.Release.DownloadUrl.AbsoluteUri };
    }

    private static void ValidateProxy(string url, string token)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint) || endpoint.Scheme != "https" || endpoint.UserInfo.Length != 0 ||
            endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 || endpoint.AbsolutePath != "/") throw new ArgumentException("请输入 Worker 的 HTTPS 根地址。");
        if (string.IsNullOrWhiteSpace(token) || token.Any(c => c < 33 || c > 126)) throw new ArgumentException("请输入有效的 Worker 访问口令。");
    }

    private static string MagnetName(string value)
    {
        foreach (string part in new Uri(value).Query.TrimStart('?').Split('&'))
            if (part.StartsWith("dn=")) return Uri.UnescapeDataString(part[3..].Replace("+", " "));
        return "磁力资源 · " + TorrentManifest.MagnetHash(value)[..12];
    }

    private async Task SaveLoopAsync()
    {
        try { while (true) { await Task.Delay(2000, saves.Token); if (dirty) Save(); } }
        catch (OperationCanceledException) when (saves.IsCancellationRequested) { }
    }

    private async Task<T> TrackAsync<T>(Task<T> task)
    {
        operations.Add(task);
        try { return await task; }
        finally { operations.Remove(task); }
    }

    private void Save()
    {
        if (saveBlocked) return;
        try { DownloadQueueStore.Save(historyPath, queue); dirty = false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        { warning = "下载列表保存失败：" + ex.Message; }
    }

    internal async Task ShutdownAsync()
    {
        closing = true; saves.Cancel(); await saveLoop;
        try { await Task.WhenAll(operations.ToArray()); }
        catch (Exception) { /* RPC callers already receive operation failures; shutdown still saves the queue. */ }
        await queue.ShutdownAsync(); Save();
    }

    public void Dispose() => saves.Dispose();
}
