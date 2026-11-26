using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SimpleDownloader;

internal enum DownloadStatus { Queued, Running, Pausing, Paused, Completed, Failed }

internal sealed class DownloadItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required ThunderRequest Request { get; set; }
    public required string Name { get; set; }
    public DownloadStatus Status { get; set; } = DownloadStatus.Queued;
    public ThunderProgress Progress { get; set; } = new("等待下载");
    public string Error { get; set; } = "";
    public string TargetKey { get; set; } = "";
    public DateTime AddedAt { get; set; } = DateTime.Now;
    [JsonIgnore] public CancellationTokenSource? Cancellation { get; set; }
    [JsonIgnore] public Task? Execution { get; set; }
    [JsonIgnore] public bool IsActive => Status is DownloadStatus.Running or DownloadStatus.Pausing;
    [JsonIgnore] public bool CanResume => Status is DownloadStatus.Paused or DownloadStatus.Failed;
    [JsonIgnore] public string StatusText => Status switch
    {
        DownloadStatus.Queued => "等待中", DownloadStatus.Running => "下载中", DownloadStatus.Pausing => "正在暂停",
        DownloadStatus.Paused => "已暂停", DownloadStatus.Completed => "已完成", _ => "下载失败"
    };
    [JsonIgnore] public double Percent => Status == DownloadStatus.Completed ? 100 :
        Progress.Total > 0 ? Math.Clamp(Progress.Downloaded * 100.0 / Progress.Total, 0, 100) : 0;
}

// Owned by the backend synchronization context. Each item owns its worker and cancellation token.
internal sealed class DownloadQueue
{
    private readonly List<DownloadItem> items = new();
    private readonly Func<ThunderRequest, IProgress<ThunderProgress>, CancellationToken, Task> run;
    private bool closing;
    private int maxParallel = 3;
    public IReadOnlyList<DownloadItem> Items => items;
    public event Action? Changed;

    public DownloadQueue(Func<ThunderRequest, IProgress<ThunderProgress>, CancellationToken, Task>? runner = null)
        => run = runner ?? ThunderDownload.RunAsync;

    public int MaxParallel
    {
        get => maxParallel;
        set { maxParallel = Math.Clamp(value, 1, 8); Pump(); Changed?.Invoke(); }
    }

    public void Restore(IEnumerable<DownloadItem> saved)
    {
        foreach (var item in saved)
        {
            if (item.Status is DownloadStatus.Running or DownloadStatus.Pausing or DownloadStatus.Queued)
                item.Status = DownloadStatus.Paused;
            item.Progress = item.Progress with { Speed = 0, P2PSpeed = 0 };
            items.Add(item);
        }
    }

    public void AddRange(IReadOnlyList<DownloadItem> additions)
    {
        if (closing) return;
        foreach (var item in additions) item.TargetKey = GetTargetKey(item.Request);
        ValidateTargets(items.Concat(additions));
        items.AddRange(additions);
        Changed?.Invoke(); Pump();
    }

    internal static string GetTargetKey(ThunderRequest request)
    {
        var parsed = DownloadSource.Parse(request.Source, request.FileName);
        return parsed.IsBt
            ? Path.Combine(request.Directory, "BT-" + (parsed.IsMagnet ? TorrentManifest.MagnetHash(parsed.Value) : TorrentManifest.Read(parsed.Value, request.Directory).InfoHash))
            : Path.Combine(request.Directory, parsed.FileName);
    }

    internal static IReadOnlyList<string> PhysicalPaths(DownloadItem item)
    {
        string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(item.Request.Directory));
        IEnumerable<string> paths;
        bool magnet = item.Request.Source.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);
        bool torrent = Path.IsPathFullyQualified(item.Request.Source) &&
            Path.GetExtension(item.Request.Source).Equals(".torrent", StringComparison.OrdinalIgnoreCase);
        if (magnet || torrent)
        {
            string? hash = magnet ? TorrentManifest.MagnetHash(item.Request.Source) : StoredTorrentHash(item.TargetKey);
            string metadata = magnet ? ThunderDownload.TorrentCachePath(hash!, item.Id.ToString("N")[..12]) : item.Request.Source;
            if (!File.Exists(metadata)) return Array.Empty<string>();
            TorrentManifest manifest;
            try { manifest = TorrentManifest.Read(metadata, directory, hash); }
            catch (Exception ex) when (ex is InvalidDataException or BencodeNET.Exceptions.BencodeException or FileNotFoundException or DirectoryNotFoundException)
            { return Array.Empty<string>(); }
            // Verified native BT tasks use per-file .bt.xltd data and a hash-named torrent copy.
            paths = manifest.Files.SelectMany(path => new[] { path, path + ".bt.xltd" });
            string torrentCopy = Path.Combine(directory, manifest.InfoHash.ToUpperInvariant() + ".torrent");
            if (!Path.GetFullPath(metadata).Equals(torrentCopy, StringComparison.OrdinalIgnoreCase) && File.Exists(torrentCopy))
            {
                try { TorrentManifest.Read(torrentCopy, directory, manifest.InfoHash); paths = paths.Append(torrentCopy); }
                catch (Exception ex) when (ex is InvalidDataException or BencodeNET.Exceptions.BencodeException or FileNotFoundException or DirectoryNotFoundException)
                { /* Preserve files that are not this task's native metadata copy. */ }
            }
        }
        else
        {
            string target = Path.GetFullPath(item.TargetKey.Length > 0 ? item.TargetKey : GetTargetKey(item.Request));
            paths = DownloadConflicts.TargetPaths(target);
        }
        return paths
            .Select(Path.GetFullPath)
            .Where(path => IsSafePhysicalPath(directory, path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string? StoredTorrentHash(string target)
    {
        string name = Path.GetFileName(target);
        return name.Length == 43 && name.StartsWith("BT-", StringComparison.OrdinalIgnoreCase) && name[3..].All(Uri.IsHexDigit)
            ? name[3..] : null;
    }

    internal static bool HasPhysicalFiles(DownloadItem item)
        => PhysicalPaths(item).Any(File.Exists);

    internal static void DeletePhysicalFiles(DownloadItem item, IReadOnlyList<string> paths)
    {
        string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(item.Request.Directory));
        foreach (string path in paths)
        {
            if (!IsSafePhysicalPath(directory, path)) throw new IOException("保存路径包含链接或已变化，已停止删除文件。");
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static bool IsSafePhysicalPath(string directory, string path)
    {
        string relative = Path.GetRelativePath(directory, path);
        if (Path.IsPathRooted(relative) || relative is "." or ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)) return false;
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                return false;
        }
        return true;
    }

    private static void ValidateTargets(IEnumerable<DownloadItem> candidates)
    {
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in candidates.Where(i => i.Status != DownloadStatus.Completed))
        {
            string key = item.TargetKey.Length > 0 ? item.TargetKey : Path.Combine(item.Request.Directory, item.Request.FileName);
            var paths = item.Request.FileName.Length == 0 ? new[] { key } : DownloadConflicts.TargetPaths(key);
            foreach (string path in paths)
                if (!targets.Add(path)) throw new ArgumentException($"列表中已有相同保存目标：{item.Name}。请继续原任务，或更换目录 / 文件名。");
        }
    }

    internal void ResumeResolved(IReadOnlyList<DownloadItem> replacements)
    {
        if (closing) return;
        var byId = replacements.ToDictionary(i => i.Id);
        foreach (var replacement in replacements)
            if (!items.Any(i => i.Id == replacement.Id && i.CanResume)) throw new InvalidOperationException("任务状态已变化，请重新操作。");
        ValidateTargets(items.Select(i => byId.GetValueOrDefault(i.Id) ?? i));
        foreach (var item in items.Where(i => byId.ContainsKey(i.Id)))
        {
            var replacement = byId[item.Id];
            item.Request = replacement.Request; item.Name = replacement.Name; item.TargetKey = replacement.TargetKey;
            item.Progress = replacement.Progress; item.Error = ""; item.Status = DownloadStatus.Queued;
        }
        Changed?.Invoke(); Pump();
    }

    public void Pause(DownloadItem item)
    {
        if (item.Status == DownloadStatus.Queued) item.Status = DownloadStatus.Paused;
        else if (item.Status == DownloadStatus.Running)
        {
            item.Status = DownloadStatus.Pausing;
            item.Progress = item.Progress with { Speed = 0, P2PSpeed = 0 };
            item.Cancellation?.Cancel();
        }
        Changed?.Invoke();
    }

    public void PauseAll()
    {
        foreach (var item in items.Where(i => i.Status == DownloadStatus.Queued)) item.Status = DownloadStatus.Paused;
        foreach (var item in items.Where(i => i.Status == DownloadStatus.Running).ToArray()) Pause(item);
        Changed?.Invoke();
    }

    public void Resume(DownloadItem item)
    {
        if (closing || !item.CanResume) return;
        item.Status = DownloadStatus.Queued; item.Error = "";
        Changed?.Invoke(); Pump();
    }

    public void ResumeAll()
    {
        if (closing) return;
        foreach (var item in items.Where(i => i.CanResume)) { item.Status = DownloadStatus.Queued; item.Error = ""; }
        Changed?.Invoke(); Pump();
    }

    public void Remove(DownloadItem item)
    {
        if (item.IsActive) return;
        items.Remove(item); Changed?.Invoke();
    }

    public void ClearCompleted() { items.RemoveAll(i => i.Status == DownloadStatus.Completed); Changed?.Invoke(); }

    private void Pump()
    {
        if (closing) return;
        while (items.Count(i => i.IsActive) < maxParallel)
        {
            var item = items.FirstOrDefault(i => i.Status == DownloadStatus.Queued);
            if (item is null) break;
            item.Status = DownloadStatus.Running;
            item.Cancellation = new CancellationTokenSource();
            item.Progress = new("正在启动迅雷引擎", Downloaded: item.Progress.Downloaded, Total: item.Progress.Total);
            // Consume overwrite permission before a synchronous history save can
            // persist an already-started restart. Pause/resume must never delete twice.
            var request = item.Request with { EngineId = item.Id.ToString("N")[..12] };
            item.Request = item.Request with { RestartExisting = false };
            item.Execution = ExecuteAsync(item, item.Cancellation, request);
        }
        Changed?.Invoke();
    }

    private async Task ExecuteAsync(DownloadItem item, CancellationTokenSource cancellation, ThunderRequest request)
    {
        // Always yield so the caller can assign Execution before a runner finishes synchronously.
        await Task.Yield();
        var updates = new Progress<ThunderProgress>(state =>
        {
            if (item.Status != DownloadStatus.Running || item.Cancellation != cancellation) return;
            item.Progress = state;
            if (!string.IsNullOrEmpty(state.Name)) item.Name = state.Name;
            Changed?.Invoke();
        });
        try
        {
            await run(request, updates, cancellation.Token);
            item.Status = DownloadStatus.Completed;
            item.Progress = item.Progress with { Stage = "下载完成", Speed = 0, P2PSpeed = 0, Completed = true };
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { item.Status = DownloadStatus.Paused; }
        catch (Exception ex) { item.Status = DownloadStatus.Failed; item.Error = ex.Message; }
        finally
        {
            item.Cancellation = null; cancellation.Dispose();
            item.Progress = item.Progress with { Speed = 0, P2PSpeed = 0 };
            Changed?.Invoke(); Pump();
        }
    }

    public async Task ShutdownAsync()
    {
        closing = true; PauseAll();
        await Task.WhenAll(items.Select(i => i.Execution ?? Task.CompletedTask));
    }
}

internal static class DownloadQueueStore
{
    internal sealed record Snapshot(int MaxParallel, List<DownloadItem> Items);
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static Snapshot Load(string path)
    {
        var snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path), Options)
            ?? throw new InvalidDataException("下载列表为空。");
        if (snapshot.Items is null || snapshot.Items.Any(i => i is null || i.Id == Guid.Empty || !Enum.IsDefined(i.Status) ||
            i.Request is null || i.Progress is null || i.Name is null || i.TargetKey is null || i.Error is null ||
            i.Request.Source is null || i.Request.Directory is null || i.Request.FileName is null || i.Request.ProxyToken is null || i.Request.ProxyUrl is null))
            throw new InvalidDataException("下载列表格式无效。");
        foreach (var item in snapshot.Items)
        {
            string token = item.Request.ProxyToken.Length == 0 ? "" : Encoding.UTF8.GetString(ProtectedData.Unprotect(
                Convert.FromBase64String(item.Request.ProxyToken), null, DataProtectionScope.CurrentUser));
            item.Request = item.Request with { ProxyToken = token };
        }
        return new(Math.Clamp(snapshot.MaxParallel, 1, 8), snapshot.Items);
    }

    public static void Save(string path, DownloadQueue queue)
    {
        var safeItems = queue.Items.Select(i => new DownloadItem
        {
            Id = i.Id, Name = i.Name, Status = i.Status, Progress = i.Progress, Error = i.Error, AddedAt = i.AddedAt, TargetKey = i.TargetKey,
            Request = i.Request with { ProxyToken = i.Request.ProxyToken.Length == 0 ? "" : Convert.ToBase64String(
                ProtectedData.Protect(Encoding.UTF8.GetBytes(i.Request.ProxyToken), null, DataProtectionScope.CurrentUser)) }
        }).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Snapshot(queue.MaxParallel, safeItems), Options), new UTF8Encoding(false));
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
