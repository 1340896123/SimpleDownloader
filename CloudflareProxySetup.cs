using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SimpleDownloader;

internal sealed record ProxyConnection(string Url, string Token, bool Verified = true);
internal sealed record CloudflareAccount(string Id, string Name)
{
    public override string ToString() => Name;
}
internal sealed record CloudflareCommandResult(int ExitCode, string Output, string Error);

internal interface ICloudflareCommands
{
    Task PrepareAsync(IProgress<string> progress, CancellationToken cancellationToken);
    Task<CloudflareCommandResult> RunAsync(string directory, IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

internal sealed class CloudflareProxySetup
{
    public static readonly string DefaultDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimpleDownloader", "Cloudflare");
    private readonly string directory;
    private readonly ICloudflareCommands commands;
    private readonly Func<ProxyConnection, CancellationToken, Task<bool>> verify;
    private static readonly SemaphoreSlim Gate = new(1);

    public CloudflareProxySetup(string? storageDirectory = null, ICloudflareCommands? cli = null,
        Func<ProxyConnection, CancellationToken, Task<bool>>? verifier = null)
    {
        directory = storageDirectory ?? DefaultDirectory;
        commands = cli ?? new CloudflareCommands(directory);
        verify = verifier ?? VerifyAsync;
    }

    public async Task<ProxyConnection> ConnectAsync(IProgress<string> progress,
        Func<IReadOnlyList<CloudflareAccount>, Task<CloudflareAccount>> chooseAccount, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(directory);
            string savedPath = Path.Combine(directory, "proxy.json");
            if (File.Exists(savedPath))
            {
                try
                {
                    var saved = ProxySettingsStore.Load(savedPath);
                    var connection = new ProxyConnection(saved.Url, saved.Token);
                    progress.Report("正在检查已保存的代理…");
                    if (await verify(connection, cancellationToken)) return connection;
                }
                catch (Exception ex) when (ex is IOException or CryptographicException or JsonException or FormatException or InvalidOperationException or KeyNotFoundException) { }
            }
            await commands.PrepareAsync(progress, cancellationToken);
            progress.Report("正在读取 Cloudflare 账户…");
            var identity = await commands.RunAsync(directory, new[] { "whoami", "--json" }, cancellationToken);
            var accounts = ParseAccounts(identity);
            if (accounts.Count == 0)
            {
                progress.Report("请在打开的浏览器中登录 Cloudflare 并完成授权。完成后会自动继续。 ");
                var login = await commands.RunAsync(directory, new[] { "login", "--browser", "true", "--scopes",
                    "account:read", "user:read", "workers:write", "workers_scripts:write" }, cancellationToken);
                if (login.ExitCode != 0) throw new InvalidOperationException("Cloudflare 授权未完成，请重试。\n" + Explain(login));
                identity = await commands.RunAsync(directory, new[] { "whoami", "--json" }, cancellationToken);
                accounts = ParseAccounts(identity);
            }
            if (accounts.Count == 0) throw new InvalidOperationException("未能读取可用的 Cloudflare 账户，请确认已完成授权。\n" + Explain(identity));
            var account = accounts.Count == 1 ? accounts[0] : await chooseAccount(accounts);
            cancellationToken.ThrowIfCancellationRequested();
            if (!accounts.Any(a => a.Id == account.Id)) throw new InvalidOperationException("请选择列表中的 Cloudflare 账户。");
            string project = Path.Combine(directory, "projects", account.Id);
            Directory.CreateDirectory(project);
            string configPath = Path.Combine(project, "wrangler.json");
            string name;
            if (File.Exists(configPath))
            {
                using var config = JsonDocument.Parse(await File.ReadAllTextAsync(configPath, cancellationToken));
                name = config.RootElement.GetProperty("name").GetString() ?? "";
                if (!Regex.IsMatch(name, "^simple-downloader-[a-f0-9]{12}$")) throw new InvalidDataException("代理部署记录无效，请检查 Cloudflare 配置目录。");
            }
            else name = "simple-downloader-" + Guid.NewGuid().ToString("N")[..12];
            string credentialPath = Path.Combine(project, "proxy.json");
            string token = File.Exists(credentialPath) ? ProxySettingsStore.Load(credentialPath).Token : Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            if (token.Length == 0) token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            // Persist the generated secret before uploading, so cancellation can be retried
            // against the same Worker without losing its credentials or creating duplicates.
            ProxySettingsStore.Save(credentialPath, "", token);
            await using (var embedded = typeof(CloudflareProxySetup).Assembly.GetManifestResourceStream("SimpleDownloader.CloudflareWorker.mjs")
                ?? throw new InvalidOperationException("缺少代理部署模板，请重新安装程序。"))
            await using (var output = File.Create(Path.Combine(project, "worker.mjs")))
                await embedded.CopyToAsync(output, cancellationToken);
            await File.WriteAllTextAsync(configPath, JsonSerializer.Serialize(new
            {
                name, account_id = account.Id, main = "worker.mjs", compatibility_date = "2026-10-01",
                workers_dev = true, preview_urls = false, send_metrics = false
            }), cancellationToken);
            string secretsPath = Path.Combine(project, "secrets-" + Guid.NewGuid().ToString("N") + ".json");
            CloudflareCommandResult deployment;
            try
            {
                await File.WriteAllTextAsync(secretsPath, JsonSerializer.Serialize(new { PROXY_TOKEN = token }), cancellationToken);
                progress.Report($"正在为「{account.Name}」创建专用代理…");
                deployment = await commands.RunAsync(project, new[] { "deploy", "--config", configPath, "--no-bundle", "--secrets-file", secretsPath }, cancellationToken);
            }
            finally { if (File.Exists(secretsPath)) File.Delete(secretsPath); }
            if (deployment.ExitCode != 0)
                throw new InvalidOperationException("代理部署未完成。首次使用 Cloudflare Workers 时，请先在控制台完成账户初始化。\n" + Explain(deployment).Replace(token, "[已隐藏]"));
            var match = Regex.Match(deployment.Output, @"https://" + Regex.Escape(name) + @"\.[a-z0-9-]+\.workers\.dev\b", RegexOptions.IgnoreCase);
            if (!match.Success) throw new InvalidOperationException("代理已部署，但未获得访问地址。请稍后重试；程序会继续使用同一个代理。");
            var result = new ProxyConnection(match.Value, token);
            ProxySettingsStore.Save(credentialPath, result.Url, result.Token);
            ProxySettingsStore.Save(savedPath, result.Url, result.Token);
            progress.Report("代理已部署，正在验证连接…");
            for (int attempt = 0; attempt < 5; attempt++)
            {
                if (await verify(result, cancellationToken)) return result;
                if (attempt < 4) await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
            return result with { Verified = false };
        }
        finally { Gate.Release(); }
    }

    internal static List<CloudflareAccount> ParseAccounts(CloudflareCommandResult result)
    {
        if (result.ExitCode != 0) return new();
        try
        {
            using var document = JsonDocument.Parse(result.Output);
            if (!document.RootElement.TryGetProperty("loggedIn", out var loggedIn) || loggedIn.ValueKind != JsonValueKind.True ||
                !document.RootElement.TryGetProperty("accounts", out var accounts) || accounts.ValueKind != JsonValueKind.Array) return new();
            return accounts.EnumerateArray().Select(a => new CloudflareAccount(a.GetProperty("id").GetString() ?? "", a.GetProperty("name").GetString() ?? "Cloudflare"))
                .Where(a => Regex.IsMatch(a.Id, "^[a-fA-F0-9]{32}$")).ToList();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return new(); }
    }

    private static string Explain(CloudflareCommandResult result)
    {
        string text = Regex.Replace(result.Error + "\n" + result.Output, @"\x1B\[[0-?]*[ -/]*[@-~]", "");
        text = Regex.Replace(text, @"(?i)(Bearer\s+|(?:access_token|refresh_token|oauth_token)[""\s:=]+)[^\s""<>]+", "$1[已隐藏]");
        return string.Join("\n", text.Split('\n').Where(line => !string.IsNullOrWhiteSpace(line)).TakeLast(8)).Trim();
    }

    public static async Task<bool> VerifyAsync(ProxyConnection connection, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(connection.Url, UriKind.Absolute, out var url) || url.Scheme != "https" || url.UserInfo.Length != 0 ||
            url.AbsolutePath != "/" || url.Query.Length != 0 || url.Fragment.Length != 0 || string.IsNullOrWhiteSpace(connection.Token) ||
            connection.Token.Any(c => c < 33 || c > 126)) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url, "/health"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", connection.Token);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == System.Net.HttpStatusCode.OK)
            {
                await response.Content.LoadIntoBufferAsync(4096).WaitAsync(timeout.Token);
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                return body.RootElement.TryGetProperty("service", out var service) && service.GetString() == "simple-downloader-proxy";
            }
            // Compatibility with previously deployed templates that do not have /health.
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                using var legacy = new HttpRequestMessage(HttpMethod.Get, new Uri(url, "/download"));
                legacy.Headers.Authorization = request.Headers.Authorization;
                using var legacyResponse = await client.SendAsync(legacy, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                await legacyResponse.Content.LoadIntoBufferAsync(4096).WaitAsync(timeout.Token);
                return legacyResponse.StatusCode == System.Net.HttpStatusCode.BadRequest &&
                    (await legacyResponse.Content.ReadAsStringAsync(timeout.Token)).Trim() == "Invalid URL";
            }
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return false; }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or InvalidOperationException) { return false; }
    }
}

internal sealed class CloudflareCommands : ICloudflareCommands
{
    internal const string WranglerVersion = "4.156.1";
    private const string NodeVersion = "24.16.0";
    private const string NodeArchiveHash = "EDACA9BD58EC8E92037DAC4E877D52F6B8F430B81C18B57E264B4E2FB111CD56";
    private readonly string root;
    private string node = "", entry = "";
    public CloudflareCommands(string rootDirectory) => root = rootDirectory;

    public async Task PrepareAsync(IProgress<string> progress, CancellationToken cancellationToken)
    {
        progress.Report("正在准备 Cloudflare 连接组件，首次使用可能需要几分钟…");
        string tools = Path.Combine(root, "tools"); Directory.CreateDirectory(tools);
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(p => p.Trim('"')).Where(p => p.Length > 0)
            .Prepend(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs"))
            .Prepend(Path.Combine(tools, "node-v" + NodeVersion + "-win-x64"));
        string npm = "";
        foreach (string path in paths)
        {
            string executable = Path.Combine(path, "node.exe"), npmEntry = Path.Combine(path, "node_modules", "npm", "bin", "npm-cli.js");
            if (!File.Exists(executable) || !File.Exists(npmEntry)) continue;
            var version = await ExecuteAsync(executable, new[] { "--version" }, tools, cancellationToken);
            if (version.ExitCode == 0 && Version.TryParse(version.Output.Trim().TrimStart('v'), out var parsed) && parsed >= new Version(22, 12))
            { node = executable; npm = npmEntry; break; }
        }
        if (node.Length == 0)
        {
            progress.Report("正在下载连接所需组件，无需手动安装 Node.js…");
            string archiveName = "node-v" + NodeVersion + "-win-x64.zip";
            string temporary = Path.Combine(tools, Guid.NewGuid().ToString("N") + ".zip");
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            try
            {
                using var response = await client.GetAsync("https://nodejs.org/dist/v" + NodeVersion + "/" + archiveName, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                response.EnsureSuccessStatusCode();
                await using (var output = File.Create(temporary)) await response.Content.CopyToAsync(output, cancellationToken);
                await using (var input = File.OpenRead(temporary))
                    if (Convert.ToHexString(await SHA256.HashDataAsync(input, cancellationToken)) != NodeArchiveHash) throw new InvalidDataException("连接组件校验失败，请重试。");
                await Task.Run(() => ZipFile.ExtractToDirectory(temporary, tools, overwriteFiles: true), cancellationToken);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            string extracted = Path.Combine(tools, Path.GetFileNameWithoutExtension(archiveName));
            node = Path.Combine(extracted, "node.exe"); npm = Path.Combine(extracted, "node_modules", "npm", "bin", "npm-cli.js");
        }
        string package = Path.Combine(tools, "wrangler-" + WranglerVersion);
        entry = Path.Combine(package, "node_modules", "wrangler", "bin", "wrangler.js");
        string marker = Path.Combine(package, "ready");
        if (!File.Exists(entry) || !File.Exists(marker))
        {
            Directory.CreateDirectory(package);
            progress.Report("正在安装 Cloudflare 官方连接组件…");
            var install = await ExecuteAsync(node, new[] { npm, "install", "--prefix", package, "--no-audit", "--no-fund", "--registry=https://registry.npmjs.org", "wrangler@" + WranglerVersion }, package, cancellationToken);
            if (install.ExitCode != 0 || !File.Exists(entry)) throw new InvalidOperationException("Cloudflare 连接组件下载失败，请检查网络后重试。");
            await File.WriteAllTextAsync(marker, WranglerVersion, cancellationToken);
        }
    }

    public async Task<CloudflareCommandResult> RunAsync(string directory, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        if (node.Length == 0 || entry.Length == 0) throw new InvalidOperationException("连接组件尚未就绪。");
        // whoami/login do not accept --profile in the pinned CLI. Use its official
        // named profile and directory binding commands, scoped to this app's data.
        if (arguments[0] == "whoami" && !arguments.Contains("--help"))
        {
            var activation = await ExecuteAsync(node, new[] { entry, "auth", "activate", "simple-downloader", root }, directory, cancellationToken);
            if (activation.ExitCode != 0) return new(1, "{\"loggedIn\":false}", "");
        }
        if (arguments[0] == "login")
            return await ExecuteAsync(node, new[] { entry, "auth", "create", "simple-downloader" }.Concat(arguments.Skip(1)).ToArray(), directory, cancellationToken, login: true);
        string[] prefix = arguments[0] == "deploy" ? new[] { entry, "--profile", "simple-downloader" } : new[] { entry };
        return await ExecuteAsync(node, prefix.Concat(arguments).ToArray(), directory, cancellationToken);
    }

    internal static async Task<CloudflareCommandResult> ExecuteAsync(string executable, IReadOnlyList<string> arguments, string directory,
        CancellationToken cancellationToken, bool login = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        info.Environment["PATH"] = Path.GetDirectoryName(executable) + Path.PathSeparator + info.Environment["PATH"];
        info.Environment["CI"] = login ? "" : "true";
        info.Environment["NO_COLOR"] = "1"; info.Environment["WRANGLER_SEND_METRICS"] = "false";
        info.Environment["npm_config_update_notifier"] = "false";
        using var child = Process.Start(info) ?? throw new InvalidOperationException("无法启动 Cloudflare 连接组件。");
        child.StandardInput.Close();
        var output = child.StandardOutput.ReadToEndAsync(); var errors = child.StandardError.ReadToEndAsync();
        try
        {
            await child.WaitForExitAsync(cancellationToken);
            return new(child.ExitCode, await output, await errors);
        }
        catch (OperationCanceledException)
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();
            await Task.WhenAll(output, errors);
            throw;
        }
    }
}
