using System.Diagnostics;
using System.Security.Cryptography;
using BencodeNET.Objects;
using SimpleDownloader;

internal static class BackendConflictChecks
{
    private static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
    private static async Task Until(Func<bool> condition, string message, int seconds = 60)
    {
        var timer = Stopwatch.StartNew();
        while (!condition()) { if (timer.Elapsed.TotalSeconds > seconds) throw new Exception(message); await Task.Delay(50); }
    }

    internal static async Task RunAsync(string temporary)
    {
        string root = Path.Combine(temporary, "conflicts"), files = Path.Combine(root, "files");
        Directory.CreateDirectory(files);
        string target = Path.Combine(files, "archive.zip");
        File.WriteAllText(target, "keep the original");
        File.WriteAllText(Path.Combine(files, "archive (1).zip"), "keep alias too");
        var requests = new List<ThunderRequest>();
        using var service = new DownloadService(Path.Combine(root, "state"), null, CancellationToken.None,
            (request, _, _) => { requests.Add(request); throw new IOException("intentional test failure"); }, Path.Combine(root, "proxy.json"));
        var options = new AddDownloadsOptions(new[] { "https://example.invalid/archive.zip" }, files);
        var conflict = service.Preflight(options).Conflicts.Single();
        Assert(conflict.Key == "0" && conflict.FileName == "archive.zip" && conflict.SuggestedName == "archive (2).zip" && conflict.CanRestart,
            "Existing file did not produce an actionable conflict");
        bool rejected = false;
        try { service.Add(options); } catch (InvalidOperationException) { rejected = true; }
        Assert(rejected && service.GetState().Items.Count == 0 && File.ReadAllText(target) == "keep the original", "Unresolved conflict modified files or queue");
        service.Add(options with { Resolutions = new[] { new DownloadResolution("0", "cancel") } });
        Assert(service.GetState().Items.Count == 0 && File.ReadAllText(target) == "keep the original", "Cancel had side effects");
        var existingAlias = options with { Resolutions = new[] { new DownloadResolution("0", "rename", "archive (1).zip") } };
        Assert(service.Preflight(existingAlias).Conflicts.Single().FileName == "archive (1).zip", "Alias collision lost the actual conflicting name");
        rejected = false;
        try { service.Preflight(options with { Resolutions = new[] { new DownloadResolution("0", "rename", "../bad.zip") } }); } catch (ArgumentException) { rejected = true; }
        Assert(rejected, "Unsafe alias accepted");
        service.Add(options with { Resolutions = new[] { new DownloadResolution("0", "rename", conflict.SuggestedName) } });
        await Until(() => service.GetState().Items.Single().Status == DownloadStatus.Failed, "Alias runner did not start");
        Assert(requests.Single().FileName == "archive (2).zip" && !requests.Single().RestartExisting && File.ReadAllText(target) == "keep the original", "Alias changed or overwrote the original");
        var owned = service.Preflight(new(new[] { "https://example.invalid/archive%20(2).zip" }, files)).Conflicts.Single();
        Assert(!owned.CanRestart, "Another list task could be overwritten");
        string id = service.GetState().Items.Single().Id.ToString();
        File.WriteAllText(Path.Combine(files, "archive (2).zip"), "late completion");
        Assert(service.CommandPreflight("resume", id).Conflicts.Single().Key == id, "Retry did not expose the existing target");
        service.Command("resume", id, new[] { new DownloadResolution(id, "cancel") });
        Assert(service.GetState().Items.Single().Status == DownloadStatus.Failed, "Cancelled retry changed status");
        service.Command("resume", id, new[] { new DownloadResolution(id, "rename", "retry.zip") });
        await Until(() => requests.Count == 2 && service.GetState().Items.Single().Status == DownloadStatus.Failed, "Renamed retry did not start");
        Assert(service.GetState().Items.Single().Name == "retry.zip" && File.ReadAllText(Path.Combine(files, "archive (2).zip")) == "late completion", "Retry alias damaged an existing target");

        var batch = new AddDownloadsOptions(new[] { "https://example.invalid/a/same.bin", "https://example.invalid/b/same.bin" }, files);
        var duplicate = service.Preflight(batch).Conflicts.Single();
        Assert(duplicate.Key == "1" && !duplicate.CanRestart, "Same-batch target was not reserved");
        rejected = false; try { service.Add(batch); } catch (InvalidOperationException) { rejected = true; }
        Assert(rejected && service.GetState().Items.Count == 1, "Unresolved batch partially enqueued");
        service.Add(batch with { Resolutions = new[] { new DownloadResolution("1", "rename", "same (1).bin") } });
        await Until(() => service.GetState().Items.Count == 3 && service.GetState().Items.All(i => i.Status == DownloadStatus.Failed), "Resolved batch failed to enqueue");
        var late = new AddDownloadsOptions(new[] { "https://example.invalid/late.bin" }, files);
        Assert(service.Preflight(late).Conflicts.Count == 0, "Free filename unexpectedly conflicted");
        File.WriteAllText(Path.Combine(files, "late.bin"), "created after preflight");
        rejected = false; try { service.Add(late); } catch (InvalidOperationException) { rejected = true; }
        Assert(rejected && service.GetState().Items.Count == 3, "A file created after preflight bypassed final validation");
        Directory.CreateDirectory(Path.Combine(files, "folder.bin"));
        Assert(!service.Preflight(new(new[] { "https://example.invalid/folder.bin" }, files)).Conflicts.Single().CanRestart, "Directory could be overwritten");
        File.WriteAllText(Path.Combine(files, "partial.bin.xltd"), "unowned SDK data");
        Assert(service.Preflight(new(new[] { "https://example.invalid/partial.bin" }, files)).Conflicts.Single().CanRestart, "Unowned SDK sidecar was silently resumed");
        await service.ShutdownAsync();

        string removalRoot = Path.Combine(root, "removal"), removalFiles = Path.Combine(removalRoot, "files");
        Directory.CreateDirectory(removalFiles);
        using var remover = new DownloadService(Path.Combine(removalRoot, "state"), null, CancellationToken.None,
            (_, _, _) => Task.CompletedTask, Path.Combine(removalRoot, "proxy.json"));
        remover.Add(new(new[] { "https://example.invalid/remove.bin" }, removalFiles));
        await Until(() => remover.GetState().Items.Single().Status == DownloadStatus.Completed, "Removal fixture did not complete");
        string removalId = remover.GetState().Items.Single().Id.ToString();
        string removalTarget = Path.Combine(removalFiles, "remove.bin");
        File.WriteAllText(removalTarget, "downloaded");
        File.WriteAllText(removalTarget + ".xltd", "partial");
        File.WriteAllText(removalTarget + ".xltd.cfg", "configuration");
        Assert(remover.RemovePreflight(removalId).HasPhysicalFiles, "Removal preflight missed physical files");
        remover.Remove(removalId, deletePhysical: false);
        Assert(File.Exists(removalTarget) && File.Exists(removalTarget + ".xltd"), "Record-only removal deleted physical files");

        remover.Add(new(new[] { "https://example.invalid/delete.bin" }, removalFiles));
        await Until(() => remover.GetState().Items.Single().Status == DownloadStatus.Completed, "Delete fixture did not complete");
        string deleteId = remover.GetState().Items.Single().Id.ToString();
        string deleteTarget = Path.Combine(removalFiles, "delete.bin");
        File.WriteAllText(deleteTarget, "downloaded");
        File.WriteAllText(deleteTarget + ".xltd", "partial");
        File.WriteAllText(deleteTarget + ".xltd.cfg", "configuration");
        Assert(remover.RemovePreflight(deleteId).HasPhysicalFiles, "Delete preflight missed physical files");
        remover.Remove(deleteId, deletePhysical: true);
        Assert(!File.Exists(deleteTarget) && !File.Exists(deleteTarget + ".xltd") && !File.Exists(deleteTarget + ".xltd.cfg"),
            "Confirmed physical-file removal retained a target file");
        await remover.ShutdownAsync();
        await BtRemovalAsync(root);
        await SharedRemovalAsync(root);

        var flags = new List<bool>();
        var queue = new DownloadQueue(async (request, _, token) => { flags.Add(request.RestartExisting); await Task.Delay(Timeout.Infinite, token); });
        var item = new DownloadItem { Name = "restart.bin", Request = new("https://example.invalid/restart.bin", files, "", FileName: "restart.bin", RestartExisting: true) };
        queue.AddRange(new[] { item });
        string history = Path.Combine(root, "one-shot.json"); DownloadQueueStore.Save(history, queue);
        Assert(!DownloadQueueStore.Load(history).Items.Single().Request.RestartExisting, "Started restart permission persisted before async execution");
        await Until(() => flags.Count == 1, "Restart runner did not start");
        queue.Pause(item); await Until(() => item.Status == DownloadStatus.Paused, "Restart did not pause");
        queue.Resume(item); await Until(() => flags.Count == 2, "Restart did not resume");
        Assert(flags.SequenceEqual(new[] { true, false }), "Resume reused destructive restart permission");
        rejected = false;
        try { queue.AddRange(new[] { new DownloadItem { Name = "restart.bin.xltd", Request = new("https://example.invalid/restart.bin.xltd", files, "", FileName: "restart.bin.xltd") } }); }
        catch (ArgumentException) { rejected = true; }
        Assert(rejected && queue.Items.Count == 1, "Queue accepted a target overlapping an SDK sidecar");
        await queue.ShutdownAsync();
        Console.WriteLine("PASS: conflict preflight, cancellation, validated aliases, batch atomicity, retry, final recheck, directory/sidecar protection, one-shot restart persistence");
    }

    private static async Task BtRemovalAsync(string root)
    {
        string fixtureRoot = Path.Combine(root, "bt-removal"), files = Path.Combine(fixtureRoot, "files");
        Directory.CreateDirectory(Path.Combine(files, "sub"));
        string source = Path.Combine(fixtureRoot, "fixture.torrent");
        var torrent = new BDictionary { ["info"] = new BDictionary
        {
            ["name"] = new BString("bundle"), ["piece length"] = new BNumber(32768), ["pieces"] = new BString(new byte[20]),
            ["files"] = new BList
            {
                new BDictionary { ["length"] = new BNumber(3), ["path"] = new BList { new BString("first.bin") } },
                new BDictionary { ["length"] = new BNumber(3), ["path"] = new BList { new BString("sub"), new BString("second.bin") } }
            }
        }};
        File.WriteAllBytes(source, torrent.EncodeAsBytes());
        var manifest = TorrentManifest.Read(source, files);
        string first = manifest.Files[0], second = manifest.Files[1], metadataCopy = Path.Combine(files, manifest.InfoHash.ToUpperInvariant() + ".torrent");
        string unrelated = Path.Combine(files, "sub", "keep.txt");
        File.WriteAllText(unrelated, "unrelated file");
        using var remover = new DownloadService(Path.Combine(fixtureRoot, "state"), null, CancellationToken.None,
            (_, _, _) => Task.CompletedTask, Path.Combine(fixtureRoot, "proxy.json"));
        remover.Add(new(new[] { source }, files));
        await Until(() => remover.GetState().Items.Single().Status == DownloadStatus.Completed, "BT removal fixture did not complete");
        string id = remover.GetState().Items.Single().Id.ToString();
        Assert(!remover.RemovePreflight(id).HasPhysicalFiles, "BT preflight included unrelated directory content");
        File.WriteAllText(first + ".bt.xltd", "partial");
        File.WriteAllText(second + ".bt.xltd", "partial");
        File.Copy(source, metadataCopy);
        Assert(remover.RemovePreflight(id).HasPhysicalFiles, "BT preflight missed native partial files");
        remover.Remove(id, deletePhysical: false);
        Assert(File.Exists(first + ".bt.xltd") && File.Exists(metadataCopy), "BT record-only removal deleted physical files");

        remover.Add(new(new[] { source }, files));
        await Until(() => remover.GetState().Items.Single().Status == DownloadStatus.Completed, "BT delete fixture did not complete");
        id = remover.GetState().Items.Single().Id.ToString();
        File.WriteAllText(first, "completed");
        File.WriteAllText(second, "completed");
        remover.Remove(id, deletePhysical: true);
        Assert(!File.Exists(first) && !File.Exists(second) && !File.Exists(first + ".bt.xltd") && !File.Exists(second + ".bt.xltd") && !File.Exists(metadataCopy),
            "BT confirmed removal retained payload or native partial files");
        Assert(File.Exists(source) && File.ReadAllText(unrelated) == "unrelated file" && Directory.Exists(Path.GetDirectoryName(second)),
            "BT removal deleted its source torrent, unrelated content, or directory");

        File.Copy(source, metadataCopy);
        remover.Add(new(new[] { metadataCopy }, files));
        await Until(() => remover.GetState().Items.Single().Status == DownloadStatus.Completed, "Hash-named source fixture did not complete");
        id = remover.GetState().Items.Single().Id.ToString();
        Assert(!remover.RemovePreflight(id).HasPhysicalFiles, "BT source torrent was treated as downloaded content");
        remover.Remove(id, deletePhysical: true);
        Assert(File.Exists(metadataCopy), "BT removal deleted a hash-named input torrent");
        File.Delete(metadataCopy);

        remover.Add(new(new[] { source }, files));
        await Until(() => remover.GetState().Items.Single().Status == DownloadStatus.Completed, "Unrelated metadata fixture did not complete");
        id = remover.GetState().Items.Single().Id.ToString();
        File.WriteAllText(metadataCopy, "unrelated content");
        File.WriteAllText(first + ".bt.xltd", "partial");
        remover.Remove(id, deletePhysical: true);
        Assert(!File.Exists(first + ".bt.xltd") && File.ReadAllText(metadataCopy) == "unrelated content", "BT removal deleted an unrelated hash-named file");
        File.Delete(metadataCopy);

        string magnet = "magnet:?xt=urn:btih:" + manifest.InfoHash;
        remover.Add(new(new[] { magnet }, files));
        await Until(() => remover.GetState().Items.Single().Status == DownloadStatus.Completed, "Magnet removal fixture did not complete");
        id = remover.GetState().Items.Single().Id.ToString();
        File.WriteAllText(first, "completed");
        Assert(!remover.RemovePreflight(id).HasPhysicalFiles, "Magnet without metadata guessed physical payloads");
        string engineId = Guid.Parse(id).ToString("N")[..12];
        string cached = ThunderDownload.TorrentCachePath(manifest.InfoHash, engineId);
        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
        try
        {
            File.WriteAllText(cached, "invalid metadata");
            Assert(!remover.RemovePreflight(id).HasPhysicalFiles, "Corrupt magnet cache guessed physical payloads");
            File.Copy(source, cached, overwrite: true);
            Assert(remover.RemovePreflight(id).HasPhysicalFiles, "Magnet cache did not resolve payload files");
            remover.Remove(id, deletePhysical: true);
            Assert(!File.Exists(first) && File.Exists(cached) && File.Exists(unrelated), "Magnet removal failed to isolate payload deletion");
        }
        finally
        {
            File.Delete(cached);
            Directory.Delete(Path.GetDirectoryName(cached)!);
            Directory.Delete(ThunderDownload.EngineDirectory(engineId));
        }
        var outside = new DownloadItem { Name = "outside.bin", Request = new("https://example.invalid/outside.bin", files, "", FileName: "outside.bin"), TargetKey = source };
        Assert(DownloadQueue.PhysicalPaths(outside).Count == 0, "Removal accepted a persisted target outside its save directory");
        await remover.ShutdownAsync();
        Console.WriteLine("PASS: BT manifest and native sidecar removal, preserve source/unrelated files/directories, magnet cache, missing metadata, save-directory boundary");
    }

    private static async Task SharedRemovalAsync(string root)
    {
        string fixtureRoot = Path.Combine(root, "shared-removal"), files = Path.Combine(fixtureRoot, "files");
        Directory.CreateDirectory(files);
        int runs = 0;
        using var service = new DownloadService(Path.Combine(fixtureRoot, "state"), null, CancellationToken.None,
            (_, _, token) => ++runs == 1 ? Task.CompletedTask : Task.Delay(Timeout.Infinite, token), Path.Combine(fixtureRoot, "proxy.json"));
        var options = new AddDownloadsOptions(new[] { "https://example.invalid/shared.bin" }, files);
        service.Add(options);
        await Until(() => service.GetState().Items.Single().Status == DownloadStatus.Completed, "Shared removal fixture did not complete");
        string id = service.GetState().Items.Single().Id.ToString(), target = Path.Combine(files, "shared.bin");
        File.WriteAllText(target, "shared payload");
        using var releaseWriter = new ManualResetEventSlim();
        var writerReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer = Task.Run(() =>
        {
            using var locks = new ThunderDownload.TargetFileLocks(new[] { target });
            writerReady.SetResult(); releaseWriter.Wait();
        });
        await writerReady.Task;
        try
        {
            bool locked = false;
            try { service.Remove(id, deletePhysical: true); } catch (IOException) { locked = true; }
            Assert(locked && service.GetState().Items.Count == 1 && File.Exists(target), "Removal bypassed the native worker target lock");
        }
        finally { releaseWriter.Set(); await writer; }
        service.Add(options with { Resolutions = new[] { new DownloadResolution("0", "restart") } });
        await Until(() => runs == 2 && service.GetState().Items[1].Status == DownloadStatus.Running, "Shared restart did not run");
        bool rejected = false;
        try { service.Remove(id, deletePhysical: true); } catch (InvalidOperationException) { rejected = true; }
        Assert(rejected && service.GetState().Items.Count == 2 && File.ReadAllText(target) == "shared payload",
            "Historical removal deleted another task's shared files");
        service.Remove(id, deletePhysical: false);
        Assert(service.GetState().Items.Count == 1 && File.Exists(target), "Record-only shared removal was blocked or deleted files");
        await service.ShutdownAsync();
        Console.WriteLine("PASS: physical removal refuses shared task targets while record-only removal remains available");
    }

    internal static async Task NativeAsync(string temporary, string projectRoot)
    {
        string root = Path.Combine(temporary, "conflict-native"), files = Path.Combine(root, "files");
        Directory.CreateDirectory(files);
        var start = new ProcessStartInfo("python") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(Path.Combine(projectRoot, "checks", "http_fixture.py"));
        using var fixture = Process.Start(start)!;
        using var service = new DownloadService(Path.Combine(root, "state"), null, CancellationToken.None, proxyPath: Path.Combine(root, "proxy.json"));
        try
        {
            string port = (await fixture.StandardOutput.ReadLineAsync())!;
            string url = $"http://127.0.0.1:{port}/existing.bin", target = Path.Combine(files, "existing.bin");
            File.WriteAllText(target, "original local content");
            var options = new AddDownloadsOptions(new[] { url }, files);
            var conflict = service.Preflight(options).Conflicts.Single();
            service.Add(options with { Resolutions = new[] { new DownloadResolution("0", "rename", conflict.SuggestedName) } });
            await Until(() => service.GetState().Items[0].Status is DownloadStatus.Completed or DownloadStatus.Failed, "Native alias stalled");
            Assert(service.GetState().Items[0].Status == DownloadStatus.Completed, service.GetState().Items[0].Error);
            Assert(File.ReadAllText(target) == "original local content", "Native alias overwrote original");
            byte[] expected = SHA256.HashData(Enumerable.Range(0, 8 * 1024 * 1024).Select(i => (byte)i).ToArray());
            Assert(SHA256.HashData(File.ReadAllBytes(Path.Combine(files, conflict.SuggestedName))).SequenceEqual(expected), "Native alias checksum mismatch");
            File.WriteAllText(target + ".xltd", "stale partial"); File.WriteAllText(target + ".xltd.cfg", "stale configuration");
            service.Add(options with { Resolutions = new[] { new DownloadResolution("0", "restart") } });
            Guid id = service.GetState().Items[1].Id;
            await Until(() => service.GetState().Items[1].Progress.Downloaded > 0, "Native restart did not replace stale sidecars");
            service.Command("pause", id.ToString());
            await Until(() => service.GetState().Items[1].Status == DownloadStatus.Paused, "Native restart did not pause");
            Assert(!File.Exists(target) && File.Exists(target + ".xltd"), "Native restart failed to start from a clean target");
            Assert(service.CommandPreflight("resume", id.ToString()).Conflicts.Count == 0, "Owned partial prompted on normal resume");
            service.Command("resume", id.ToString());
            await Until(() => service.GetState().Items[1].Status is DownloadStatus.Completed or DownloadStatus.Failed, "Native restarted transfer stalled after resume");
            Assert(service.GetState().Items[1].Status == DownloadStatus.Completed, service.GetState().Items[1].Error);
            Assert(SHA256.HashData(File.ReadAllBytes(target)).SequenceEqual(expected), "Native restart checksum mismatch");
            Assert(!File.Exists(target + ".xltd") && !File.Exists(target + ".xltd.cfg"), "Native restart retained stale sidecars");
            Console.WriteLine("PASS: real SDK alias preserves original, confirmed restart clears actual SDK sidecars, pause/resume retains partial data, SHA-256");
        }
        finally
        {
            await service.ShutdownAsync();
            if (!fixture.HasExited) fixture.Kill();
            await fixture.WaitForExitAsync();
        }
    }
}
