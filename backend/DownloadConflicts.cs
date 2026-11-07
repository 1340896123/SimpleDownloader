namespace SimpleDownloader;

internal sealed record DownloadResolution(string Key, string Action, string FileName = "");
internal sealed record DownloadConflict(string Key, string FileName, string Directory, string SuggestedName, bool CanRestart, string Reason);
internal sealed record DownloadPreflight(IReadOnlyList<DownloadConflict> Conflicts);

// Preflight is advisory. The service builds the same plan again immediately before
// changing the queue, and workers retain the cross-process target lock.
internal static class DownloadConflicts
{
    internal sealed record Plan(List<DownloadItem> Items, List<DownloadConflict> Conflicts, bool Cancelled);

    internal static Plan Prepare(IReadOnlyList<DownloadItem> existing, List<DownloadItem> candidates,
        DownloadResolution[]? resolutions, bool resuming = false)
    {
        var choices = new Dictionary<string, DownloadResolution>(StringComparer.Ordinal);
        var keys = candidates.Select((item, index) => resuming ? item.Id.ToString() : index.ToString()).ToHashSet(StringComparer.Ordinal);
        foreach (var choice in resolutions ?? Array.Empty<DownloadResolution>())
        {
            if (choice is null || choice.Key is null || !keys.Contains(choice.Key) || !choices.TryAdd(choice.Key, choice) ||
                choice.Action is not ("rename" or "restart" or "cancel"))
                throw new ArgumentException("同名文件处理选项无效，请重新选择。");
        }
        if (choices.Values.Any(c => c.Action == "cancel")) return new(candidates, new(), true);

        var conflicts = new List<DownloadConflict>();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < candidates.Count; index++)
        {
            var item = candidates[index];
            string key = resuming ? item.Id.ToString() : index.ToString();
            choices.TryGetValue(key, out var choice);
            var parsed = DownloadSource.Parse(item.Request.Source, item.Request.FileName);
            if (parsed.IsBt)
            {
                if (choice is not null) throw new ArgumentException("磁力和种子任务请更换保存目录。");
                item.TargetKey = DownloadQueue.GetTargetKey(item.Request);
                reserved.Add(item.TargetKey);
                continue;
            }
            string name = parsed.FileName;
            if (choice?.Action == "rename" || (choice?.Action == "restart" && !string.IsNullOrEmpty(choice.FileName)))
            {
                name = choice.FileName ?? "";
                DownloadSource.ValidateFileName(name);
                item.Request = item.Request with { FileName = name, RestartExisting = false };
                item.Name = name;
                item.Progress = new("等待下载");
            }
            item.TargetKey = DownloadQueue.GetTargetKey(item.Request);
            string target = item.TargetKey;
            bool owned = existing.Any(other => other.Id != item.Id && other.Status != DownloadStatus.Completed &&
                TargetPaths(StoredTarget(other)).Intersect(TargetPaths(target), StringComparer.OrdinalIgnoreCase).Any());
            bool inBatch = TargetPaths(target).Any(reserved.Contains);
            bool directory = TargetPaths(target).Any(System.IO.Directory.Exists);
            bool temporary = TargetPaths(target).Skip(1).Any(File.Exists);
            bool file = File.Exists(target);
            bool sameResume = resuming && choice?.Action != "rename";
            bool restart = choice?.Action == "restart" || item.Request.RestartExisting;
            bool canRestart = !owned && !inBatch && !directory;
            bool conflict = owned || inBatch || directory || ((file || (temporary && !sameResume)) && !restart);
            if (restart && !canRestart) conflict = true;
            if (conflict)
            {
                string reason = owned ? "列表中已有相同保存目标，请继续原任务或使用别名。" :
                    inBatch ? "本次添加的其他来源使用了相同文件名，请使用别名。" :
                    directory ? "目标位置存在同名文件夹，请使用别名。" :
                    file ? "保存位置已存在同名文件。" : "保存位置已有同名下载的临时文件。";
                conflicts.Add(new(key, name, item.Request.Directory, SuggestName(name, item.Request.Directory, existing, reserved), canRestart, reason));
            }
            else if (restart)
            {
                item.Request = item.Request with { RestartExisting = true };
                item.Progress = new("等待重新下载");
            }
            foreach (string path in TargetPaths(target)) reserved.Add(path);
        }
        return new(candidates, conflicts, false);
    }

    internal static IEnumerable<string> TargetPaths(string target)
    {
        yield return target;
        // These are the actual SDK sidecars verified with a paused native HTTP task.
        yield return target + ".xltd";
        yield return target + ".xltd.cfg";
    }

    private static string StoredTarget(DownloadItem item)
        => item.TargetKey.Length > 0 ? item.TargetKey : DownloadQueue.GetTargetKey(item.Request);

    private static string SuggestName(string name, string directory, IReadOnlyList<DownloadItem> existing, HashSet<string> reserved)
    {
        string extension = Path.GetExtension(name), stem = name[..(name.Length - extension.Length)];
        var occupied = existing.Where(i => i.Status != DownloadStatus.Completed).SelectMany(i => TargetPaths(StoredTarget(i)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int suffix = 1; suffix <= 10000; suffix++)
        {
            string candidate = $"{stem} ({suffix}){extension}";
            string path = Path.Combine(directory, candidate);
            if (!TargetPaths(path).Any(p => occupied.Contains(p) || reserved.Contains(p) || File.Exists(p) || System.IO.Directory.Exists(p)))
                return candidate;
        }
        throw new IOException("无法生成可用的别名，请手动更换文件名或目录。");
    }
}
