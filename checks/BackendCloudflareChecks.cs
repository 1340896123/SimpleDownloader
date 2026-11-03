using System.Text.Json;
using SimpleDownloader;

internal static class BackendCloudflareChecks
{
    private static void Assert(bool value, string message) { if (!value) throw new Exception(message); }

    public static async Task RunAsync(string temporary, string root)
    {
        string state = Path.Combine(temporary, "cloudflare");
        var fake = new FakeCommands(); int verifications = 0;
        var connector = new CloudflareProxySetup(state, fake, (_, _) => Task.FromResult(++verifications > 0));
        var result = await connector.ConnectAsync(new Progress<string>(), accounts => Task.FromResult(accounts[1]), CancellationToken.None);
        Assert(result.Url.EndsWith(".fixture.workers.dev") && result.Token.Length == 64, "Automatic proxy URL or secret missing");
        Assert(fake.LoggedIn && fake.Deployments == 1, "Login or deployment was skipped");
        Assert(fake.AccountId == FakeCommands.SecondAccount, "Selected account not used");
        Assert(!Directory.EnumerateFiles(state, "secrets-*.json", SearchOption.AllDirectories).Any(), "Plaintext deployment secret was retained");
        Assert(!File.ReadAllText(Path.Combine(state, "proxy.json")).Contains(result.Token), "Saved proxy secret is plaintext");
        var cached = await connector.ConnectAsync(new Progress<string>(), _ => throw new Exception("Cached connection requested account choice"), CancellationToken.None);
        Assert(cached.Url == result.Url && fake.Deployments == 1, "Cached connection redeployed a Worker");
        // Reuse the same Worker and encrypted token after a failed deployment.
        var retryCli = new FakeCommands { FailDeploy = true };
        string retryState = Path.Combine(temporary, "cloudflare-retry");
        var retryConnector = new CloudflareProxySetup(retryState, retryCli, (_, _) => Task.FromResult(true));
        bool failed = false;
        try { await retryConnector.ConnectAsync(new Progress<string>(), a => Task.FromResult(a[0]), CancellationToken.None); }
        catch (InvalidOperationException ex) { failed = ex.Message.Contains("部署未完成"); }
        Assert(failed, "Deployment failure was swallowed");
        Assert(!Directory.EnumerateFiles(retryState, "secrets-*.json", SearchOption.AllDirectories).Any(), "Failed deployment leaked its secret file");
        string previousName = retryCli.WorkerName, previousToken = retryCli.Secret;
        retryCli.FailDeploy = false;
        await retryConnector.ConnectAsync(new Progress<string>(), a => Task.FromResult(a[0]), CancellationToken.None);
        Assert(retryCli.WorkerName == previousName && retryCli.Secret == previousToken, "Retry rotated or duplicated an existing Worker");
        var cancelCli = new FakeCommands { CancelDeploy = true };
        string cancelState = Path.Combine(temporary, "cloudflare-cancel");
        var cancelConnector = new CloudflareProxySetup(cancelState, cancelCli, (_, _) => Task.FromResult(true));
        using var cts = new CancellationTokenSource();
        var pending = cancelConnector.ConnectAsync(new Progress<string>(), a => Task.FromResult(a[0]), cts.Token);
        cts.Cancel();
        try { await pending; throw new Exception("Cancellation was ignored"); } catch (OperationCanceledException) { }
        Assert(!Directory.EnumerateFiles(cancelState, "secrets-*.json", SearchOption.AllDirectories).Any(), "Cancelled deployment leaked its secret file");
        Assert(!await CloudflareProxySetup.VerifyAsync(new("http://bad.example", "token"), CancellationToken.None), "Non-HTTPS proxy accepted");
        Assert(!await CloudflareProxySetup.VerifyAsync(new("https://good.example/path", "token"), CancellationToken.None), "Non-root proxy accepted");
        Console.WriteLine("PASS: Cloudflare login/deploy flow, account selection, encrypted save, reuse, retry identity, cancellation cleanup");
    }

    public static async Task RealToolsAsync(string temporary)
    {
        var tools = new CloudflareCommands(CloudflareProxySetup.DefaultDirectory);
        await tools.PrepareAsync(new Progress<string>(Console.WriteLine), CancellationToken.None);
        string project = Path.Combine(temporary, "dry-run"); Directory.CreateDirectory(project);
        using var resource = typeof(CloudflareProxySetup).Assembly.GetManifestResourceStream("SimpleDownloader.CloudflareWorker.mjs")!;
        using (var output = File.Create(Path.Combine(project, "worker.mjs"))) await resource.CopyToAsync(output);
        await File.WriteAllTextAsync(Path.Combine(project, "wrangler.json"), JsonSerializer.Serialize(new
        { name = "simple-downloader-dry-run", main = "worker.mjs", compatibility_date = "2026-10-01", workers_dev = true, send_metrics = false }));
        var dryRun = await tools.RunAsync(project, new[] { "deploy", "--dry-run", "--no-bundle" }, CancellationToken.None);
        Assert(dryRun.ExitCode == 0, "Real Wrangler dry run failed: " + dryRun.Error);
        var help = await tools.RunAsync(project, new[] { "whoami", "--help" }, CancellationToken.None);
        Assert(help.ExitCode == 0 && help.Output.Contains("--json"), "Wrangler profile / JSON command unsupported");
        var authHelp = await tools.RunAsync(project, new[] { "auth", "create", "--help" }, CancellationToken.None);
        Assert(authHelp.ExitCode == 0 && authHelp.Output.Contains("--scopes"), "Wrangler named authorization unsupported");
        Console.WriteLine("PASS: actual pinned Cloudflare CLI, named auth profile, embedded Worker deploy dry run (no cloud changes)");
    }

    private sealed class FakeCommands : ICloudflareCommands
    {
        public const string SecondAccount = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        public bool LoggedIn, FailDeploy, CancelDeploy;
        public int Deployments;
        public string AccountId = "", WorkerName = "", Secret = "";
        public Task PrepareAsync(IProgress<string> progress, CancellationToken cancellationToken) => Task.CompletedTask;
        public async Task<CloudflareCommandResult> RunAsync(string directory, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            if (arguments[0] == "whoami") return LoggedIn ? new(0, JsonSerializer.Serialize(new
            { loggedIn = true, accounts = new[] { new { id = new string('a', 32), name = "First" }, new { id = SecondAccount, name = "Second" } } }), "") : new(1, "{\"loggedIn\":false}", "");
            if (arguments[0] == "login") { LoggedIn = true; return new(0, "", ""); }
            if (arguments[0] != "deploy") throw new Exception("Unexpected Cloudflare command");
            Deployments++;
            using var config = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "wrangler.json"), cancellationToken));
            WorkerName = config.RootElement.GetProperty("name").GetString()!; AccountId = config.RootElement.GetProperty("account_id").GetString()!;
            int secretIndex = arguments.ToList().IndexOf("--secrets-file") + 1;
            using var secrets = JsonDocument.Parse(await File.ReadAllTextAsync(arguments[secretIndex], cancellationToken));
            Secret = secrets.RootElement.GetProperty("PROXY_TOKEN").GetString()!;
            Assert(!File.ReadAllText(Path.Combine(directory, "wrangler.json")).Contains(Secret), "Secret embedded in public Worker configuration");
            if (CancelDeploy) await Task.Delay(Timeout.Infinite, cancellationToken);
            if (FailDeploy) return new(1, "", "fixture deployment error");
            return new(0, "Deployed https://" + WorkerName + ".fixture.workers.dev", "");
        }
    }
}
