using System.Text.Json;
using SimpleDownloader;

internal static class CloudflareChecks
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
        await InterfaceAsync(temporary, root);
        Console.WriteLine("PASS: Cloudflare login/deploy flow, account selection, encrypted save, reuse, retry identity, cancellation cleanup, proxy autofill UI");
    }

    private static async Task InterfaceAsync(string temporary, string root)
    {
        string settings = Path.Combine(temporary, "quick-connect.json");
        using var form = new NewDownloadForm(temporary, _ => { }, settings, async _ =>
        { await Task.Delay(120); return new("https://generated.fixture.workers.dev", "generated-fixture-token"); });
        form.Show(); await Task.Delay(150);
        var button = Controls(form).OfType<Button>().First(c => c.AccessibleName == "一键获取");
        var source = Controls(form).OfType<TextBox>().First(c => c.AccessibleName == "下载来源");
        source.Text = "https://github.com/example/project/releases/download/v1/app.zip";
        button.PerformClick(); await Task.Delay(30); Assert(!button.Enabled, "Quick connect has no busy feedback");
        await Task.Delay(180);
        var url = Controls(form).OfType<TextBox>().First(c => c.AccessibleName == "代理地址");
        var token = Controls(form).OfType<TextBox>().First(c => c.AccessibleName == "访问口令");
        Assert(button.Enabled && url.Text == "https://generated.fixture.workers.dev" && token.Text == "generated-fixture-token", "Quick connect did not autofill inputs");
        Assert(Controls(form).OfType<CheckBox>().First(c => c.AccessibleName == "使用 Cloudflare 代理").Checked, "Quick connect did not enable proxy");
        Assert(source.Text.Contains("app.zip") && ProxySettingsStore.Load(settings).Token == token.Text, "Connect lost source text or encrypted settings");
        Assert(!File.ReadAllText(settings).Contains("generated-fixture-token"), "Quick connect saved plaintext secret");
        Assert(button.Bounds.Right <= button.Parent!.ClientSize.Width, "Quick connect button overflows its toolbar");
        string screenshots = Path.Combine(root, "obj", "ui-review"); Directory.CreateDirectory(screenshots);
        using (var bitmap = new Bitmap(form.Width, form.Height))
        { form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height)); bitmap.Save(Path.Combine(screenshots, "proxy-quick-connect.png")); }
        form.Close();
        using var busy = new CloudflareConnectForm(async (progress, _, ct) =>
        { progress.Report("请在浏览器中完成 Cloudflare 授权，完成后会自动继续。"); await Task.Delay(Timeout.Infinite, ct); return null!; });
        busy.Show(); await Task.Delay(160);
        using (var bitmap = new Bitmap(busy.Width, busy.Height))
        { busy.DrawToBitmap(bitmap, new Rectangle(0, 0, busy.Width, busy.Height)); bitmap.Save(Path.Combine(screenshots, "proxy-authorize.png")); }
        Controls(busy).OfType<Button>().First(c => c.AccessibleName == "取消").PerformClick();
        await Task.Delay(100); Assert(!busy.Visible, "Connection cancellation did not close dialog");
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

    private static IEnumerable<Control> Controls(Control root)
    { foreach (Control control in root.Controls) { yield return control; foreach (var child in Controls(control)) yield return child; } }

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
