using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SimpleDownloader;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new DownloadForm());
    }
}

internal sealed class DownloadForm : Form
{
    private readonly TextBox source = new() { Dock = DockStyle.Fill, PlaceholderText = "https:// 或 magnet:? 链接，也可选择种子文件" };
    private readonly TextBox destination = new() { Dock = DockStyle.Fill, Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads") };
    private readonly Button chooseTorrent = new() { Text = "选择种子", AutoSize = true };
    private readonly Button chooseFolder = new() { Text = "选择目录", AutoSize = true };
    private readonly Button start = new() { Text = "开始下载", AutoSize = true };
    private readonly Button stop = new() { Text = "停止", AutoSize = true, Enabled = false };
    private readonly CheckBox useProxy = new() { Text = "使用 Cloudflare 代理下载 HTTP/HTTPS 文件", AutoSize = true };
    private readonly TextBox fileName = new() { Dock = DockStyle.Fill, PlaceholderText = "可选，留空时使用链接中的文件名" };
    private readonly TextBox proxyUrl = new() { Dock = DockStyle.Fill, PlaceholderText = "https://你的 Worker 地址" };
    private readonly TextBox proxyToken = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true, PlaceholderText = "Worker 访问口令" };
    private readonly NumericUpDown connections = new() { Minimum = 1, Maximum = 8, Value = 4, Width = 60 };
    private readonly ComboBox engineChoice = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 165 };
    private readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Height = 20 };
    private readonly Label status = new() { Dock = DockStyle.Fill, AutoSize = true, Text = "准备就绪" };
    private readonly TextBox log = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9) };
    private Process? process;
    private CancellationTokenSource? probeCancellation;
    private CancellationTokenSource? thunderCancellation;
    private readonly System.Windows.Forms.Timer proxySaveTimer = new() { Interval = 750 };
    private readonly string proxySettingsPath = Path.Combine(AppContext.BaseDirectory, "proxy.json");
    private bool proxySettingsDirty;
    private bool stopping;

    public DownloadForm()
    {
        Text = "简易下载器";
        Font = new Font("Microsoft YaHei UI", 10);
        ClientSize = new Size(720, 600);
        MinimumSize = new Size(600, 500);
        StartPosition = FormStartPosition.CenterScreen;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 3, RowCount = 11 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 85));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int i = 0; i < 10; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label { Text = "下载来源", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        layout.Controls.Add(source, 1, 0); layout.Controls.Add(chooseTorrent, 2, 0);
        layout.Controls.Add(new Label { Text = "保存位置", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        layout.Controls.Add(destination, 1, 1); layout.Controls.Add(chooseFolder, 2, 1);
        layout.Controls.Add(new Label { Text = "文件名", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        layout.Controls.Add(fileName, 1, 2); layout.SetColumnSpan(fileName, 2);
        layout.Controls.Add(useProxy, 1, 3); layout.SetColumnSpan(useProxy, 2);
        layout.Controls.Add(new Label { Text = "代理地址", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 4);
        layout.Controls.Add(proxyUrl, 1, 4); layout.SetColumnSpan(proxyUrl, 2);
        layout.Controls.Add(new Label { Text = "访问口令", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 5);
        layout.Controls.Add(proxyToken, 1, 5); layout.SetColumnSpan(proxyToken, 2);
        proxyUrl.Enabled = proxyToken.Enabled = false;
        connections.Enabled = false;
        useProxy.CheckedChanged += (_, _) => proxyUrl.Enabled = proxyToken.Enabled = connections.Enabled = useProxy.Checked;
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(0, 8, 0, 4) };
        actions.Controls.Add(start); actions.Controls.Add(stop);
        engineChoice.Items.AddRange(new object[] { "标准下载", "迅雷开放 SDK" });
        engineChoice.SelectedIndex = 0;
        actions.Controls.Add(engineChoice);
        actions.Controls.Add(new Label { Text = "代理连接数", AutoSize = true, Padding = new Padding(12, 6, 0, 0) });
        actions.Controls.Add(connections);
        layout.Controls.Add(actions, 1, 6); layout.SetColumnSpan(actions, 2);
        layout.Controls.Add(status, 1, 7); layout.SetColumnSpan(status, 2);
        layout.Controls.Add(progress, 1, 8); layout.SetColumnSpan(progress, 2);
        layout.Controls.Add(new Label { Text = "下载记录", AutoSize = true, Margin = new Padding(0, 12, 0, 4) }, 1, 9);
        layout.Controls.Add(log, 1, 10); layout.SetColumnSpan(log, 2);
        Controls.Add(layout);
        chooseTorrent.Click += (_, _) => { using var dialog = new OpenFileDialog { Filter = "种子文件 (*.torrent)|*.torrent", CheckFileExists = true }; if (dialog.ShowDialog(this) == DialogResult.OK) source.Text = dialog.FileName; };
        chooseFolder.Click += (_, _) => { using var dialog = new FolderBrowserDialog { SelectedPath = destination.Text }; if (dialog.ShowDialog(this) == DialogResult.OK) destination.Text = dialog.SelectedPath; };
        start.Click += async (_, _) => await StartDownloadAsync();
        stop.Click += (_, _) => StopDownload();
        FormClosing += (_, _) =>
        {
            proxySaveTimer.Stop();
            if (proxySettingsDirty && !SaveProxySettings())
                MessageBox.Show(this, "代理配置未能保存到程序目录，请检查目录写入权限。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            StopDownload();
        };
        LoadProxySettings();
        proxySaveTimer.Tick += (_, _) => { proxySaveTimer.Stop(); SaveProxySettings(); };
        proxyUrl.TextChanged += (_, _) => ScheduleProxySave();
        proxyToken.TextChanged += (_, _) => ScheduleProxySave();
    }

    private void LoadProxySettings()
    {
        string legacyPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimpleDownloader", "proxy.json");
        string path = File.Exists(proxySettingsPath) ? proxySettingsPath : legacyPath;
        if (!File.Exists(path)) return;
        try
        {
            var settings = ProxySettingsStore.Load(path);
            proxyUrl.Text = settings.Url;
            proxyToken.Text = settings.Token;
            useProxy.Checked = settings.Url.Length > 0 && settings.Token.Length > 0;
            if (path == legacyPath)
            {
                proxySettingsDirty = true;
                SaveProxySettings();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Text.Json.JsonException or FormatException or CryptographicException or KeyNotFoundException or InvalidOperationException)
        {
            status.Text = "无法读取代理配置，请手动输入代理地址和口令。";
        }
    }

    private void ScheduleProxySave()
    {
        proxySettingsDirty = true;
        proxySaveTimer.Stop();
        proxySaveTimer.Start();
    }

    private bool SaveProxySettings()
    {
        if (!proxySettingsDirty) return true;
        try
        {
            ProxySettingsStore.Save(proxySettingsPath, proxyUrl.Text.Trim(), proxyToken.Text);
            proxySettingsDirty = false;
            if (status.Text == "无法保存代理配置，请检查程序目录写入权限。") status.Text = "准备就绪";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or CryptographicException or NotSupportedException)
        {
            status.Text = "无法保存代理配置，请检查程序目录写入权限。";
            return false;
        }
    }

    private async Task StartDownloadAsync()
    {
        string input = source.Text.Trim();
        bool torrent = File.Exists(input) && Path.GetExtension(input).Equals(".torrent", StringComparison.OrdinalIgnoreCase);
        if (!torrent && (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https" && uri.Scheme != "magnet")))
        {
            MessageBox.Show(this, "请输入 HTTP、HTTPS 或磁力链接，或者选择有效的种子文件。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(destination.Text)) { MessageBox.Show(this, "请选择保存位置。", Text); return; }
        if (fileName.Text.Trim().Length > 0 && !IsValidFileName(fileName.Text.Trim()))
        { MessageBox.Show(this, "文件名无效，请填写有效的文件名。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        if (engineChoice.SelectedIndex == 1)
        {
            await StartThunderDownloadAsync(input, torrent);
            return;
        }
        string? proxiedInput = null;
        string? outputName = null;
        if (useProxy.Checked)
        {
            if (!Uri.TryCreate(input, UriKind.Absolute, out var original) || (original.Scheme != Uri.UriSchemeHttp && original.Scheme != Uri.UriSchemeHttps) || original.UserInfo.Length != 0)
            { MessageBox.Show(this, "代理支持 HTTP 或 HTTPS 链接。磁力链接和种子请取消勾选代理。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            if (!Uri.TryCreate(proxyUrl.Text.Trim(), UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttps || endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 || endpoint.AbsolutePath != "/")
            { MessageBox.Show(this, "请输入 Worker 的 HTTPS 根地址，例如 https://example.workers.dev。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            if (string.IsNullOrWhiteSpace(proxyToken.Text) || proxyToken.Text.Any(c => c < 33 || c > 126))
            { MessageBox.Show(this, "请输入 Worker 访问口令。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            outputName = fileName.Text.Trim();
            if (outputName.Length == 0) outputName = Uri.UnescapeDataString(original.Segments.Last()).Trim('/');
            if (outputName.Length == 0) outputName = "download";
            if (!IsValidFileName(outputName))
            { MessageBox.Show(this, "文件名无效，请手动填写有效的文件名。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            proxiedInput = new Uri(endpoint, "/download?url=" + Uri.EscapeDataString(input)).AbsoluteUri;
        }
        start.Enabled = false; stop.Enabled = true; chooseTorrent.Enabled = false; chooseFolder.Enabled = false;
        useProxy.Enabled = proxyUrl.Enabled = proxyToken.Enabled = connections.Enabled = engineChoice.Enabled = false;
        source.ReadOnly = true; destination.ReadOnly = true; fileName.ReadOnly = true; stopping = false; progress.Value = 0; log.Clear(); status.Text = "正在启动...";
        try
        {
            string directory = Path.GetFullPath(destination.Text.Trim());
            Directory.CreateDirectory(directory);
            string engine = ExtractEngine();
            int connectionCount = 1;
            if (proxiedInput is not null && connections.Value > 1)
            {
                status.Text = "正在检测分段下载支持...";
                using var cancellation = new CancellationTokenSource();
                probeCancellation = cancellation;
                connectionCount = await SupportsParallelDownloadAsync(proxiedInput, proxyToken.Text, cancellation.Token) ? (int)connections.Value : 1;
                probeCancellation = null;
                if (stopping) { status.Text = "已停止。"; return; }
                log.AppendText(connectionCount > 1 ? $"使用最多 {connectionCount} 个代理连接。\r\n" : "当前来源无法确认支持分段，使用单连接。\r\n");
            }
            var info = new ProcessStartInfo(engine) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = proxiedInput is not null, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            if (proxiedInput is not null) info.StandardInputEncoding = new UTF8Encoding(false);
            foreach (var arg in new[] { "--no-conf", "--dir=" + directory, "--continue=true", "--auto-file-renaming=false", "--allow-overwrite=false", "--seed-time=0", "--summary-interval=5", "--console-log-level=notice", "--enable-color=false" }) info.ArgumentList.Add(arg);
            if (proxiedInput is not null)
            {
                info.ArgumentList.Add("--split=" + connectionCount);
                info.ArgumentList.Add("--max-connection-per-server=" + connectionCount);
                info.ArgumentList.Add("--min-split-size=8M");
                info.ArgumentList.Add("--input-file=-");
            }
            else
            {
                if (!torrent && !input.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) && fileName.Text.Trim().Length > 0)
                    info.ArgumentList.Add("--out=" + fileName.Text.Trim());
                info.ArgumentList.Add("--"); info.ArgumentList.Add(input);
            }
            using var child = new Process { StartInfo = info, EnableRaisingEvents = true };
            process = child;
            child.Start();
            if (proxiedInput is not null)
            {
                await child.StandardInput.WriteLineAsync(proxiedInput);
                await child.StandardInput.WriteLineAsync(" header=Authorization: Bearer " + proxyToken.Text);
                await child.StandardInput.WriteLineAsync(" out=" + outputName);
                child.StandardInput.Close();
            }
            var output = ReadLinesAsync(child.StandardOutput);
            var errors = ReadLinesAsync(child.StandardError);
            await child.WaitForExitAsync();
            await Task.WhenAll(output, errors);
            status.Text = stopping ? "已停止，可以使用相同的来源和保存位置继续下载。" : child.ExitCode == 0 ? "下载完成" : $"下载失败（错误代码 {child.ExitCode}），请查看下载记录。";
            if (!stopping && child.ExitCode == 0) progress.Value = 100;
        }
        catch (OperationCanceledException) when (stopping) { status.Text = "已停止。"; }
        catch (Exception ex) { status.Text = "下载未能启动"; MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { probeCancellation = null; process = null; SetDownloadControls(false); }
    }

    private async Task StartThunderDownloadAsync(string input, bool torrent)
    {
        if (torrent || !Uri.TryCreate(input, UriKind.Absolute, out var original) ||
            (original.Scheme != Uri.UriSchemeHttp && original.Scheme != Uri.UriSchemeHttps) || original.UserInfo.Length != 0)
        { MessageBox.Show(this, "迅雷开放 SDK 仅支持 HTTP/HTTPS 链接。磁力和种子请选择标准下载。", Text); return; }
        if (useProxy.Checked)
        { MessageBox.Show(this, "迅雷开放 SDK 需要使用原始链接，请取消勾选 Cloudflare 代理。", Text); return; }
        string output = fileName.Text.Trim();
        if (output.Length == 0) output = Uri.UnescapeDataString(original.Segments.Last()).Trim('/');
        if (output.Length == 0 || !IsValidFileName(output))
        { MessageBox.Show(this, "请填写有效的文件名。", Text); return; }
        string directory;
        try { directory = Path.GetFullPath(destination.Text.Trim()); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { MessageBox.Show(this, ex.Message, Text); return; }
        if (File.Exists(Path.Combine(directory, output)))
        { MessageBox.Show(this, "目标文件已存在，请更换文件名或目录。", Text); return; }
        using var credentials = new ThunderCredentialsForm();
        if (credentials.ShowDialog(this) != DialogResult.OK) return;
        string appId = credentials.AppId;
        string token = credentials.LoginToken;
        using var cancellation = new CancellationTokenSource();
        thunderCancellation = cancellation;
        stopping = false;
        SetDownloadControls(true);
        progress.Value = 0; log.Clear(); status.Text = "正在启动迅雷 SDK...";
        bool active = true;
        var updates = new Progress<ThunderProgress>(state =>
        {
            if (!active || IsDisposed || Disposing) return;
            if (state.Total > 0) progress.Value = (int)Math.Min(100, state.Downloaded * 100.0 / state.Total);
            string p2p = state.P2PBytes is ulong bytes ? FormatBytes(bytes) : "不可用";
            status.Text = $"已下载 {FormatBytes(state.Downloaded)} / {FormatBytes(state.Total)}，速度 {FormatBytes(state.Speed)}/s，P2P {p2p}";
        });
        try
        {
            ThunderProgress result = await ThunderOpenDownload.RunAsync(appId, token, input, directory, output, updates, cancellation.Token);
            active = false;
            progress.Value = 100;
            string p2p = result.P2PBytes is ulong bytes ? FormatBytes(bytes) : "不可用";
            status.Text = $"迅雷下载完成，P2P 接收 {p2p}。";
            log.AppendText($"迅雷任务完成。P2P 接收：{p2p}。\r\n");
        }
        catch (OperationCanceledException) when (stopping) { status.Text = "已停止迅雷下载。"; }
        catch (Exception ex) { status.Text = "迅雷下载失败。"; MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { active = false; thunderCancellation = null; SetDownloadControls(false); }
    }

    private static string FormatBytes(ulong value)
    {
        string[] units = { "B", "KiB", "MiB", "GiB", "TiB" };
        double size = value;
        int unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return $"{size:0.##} {units[unit]}";
    }

    private void SetDownloadControls(bool busy)
    {
        start.Enabled = !busy; stop.Enabled = busy; chooseTorrent.Enabled = !busy; chooseFolder.Enabled = !busy;
        useProxy.Enabled = engineChoice.Enabled = !busy;
        proxyUrl.Enabled = proxyToken.Enabled = connections.Enabled = !busy && useProxy.Checked;
        source.ReadOnly = destination.ReadOnly = fileName.ReadOnly = busy;
    }

    private static async Task<bool> SupportsParallelDownloadAsync(string url, string token, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var headRequest = new HttpRequestMessage(HttpMethod.Head, url);
            using var head = await client.SendAsync(headRequest, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            string type = head.Content.Headers.ContentType?.MediaType ?? "";
            if (!head.IsSuccessStatusCode || head.Content.Headers.ContentLength is not long size || size < 16L * 1024 * 1024 ||
                !head.Headers.AcceptRanges.Contains("bytes", StringComparer.OrdinalIgnoreCase) ||
                Regex.IsMatch(type, @"^(text/|application/(json|javascript|xml)|image/svg\+xml)", RegexOptions.IgnoreCase)) return false;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Range = new RangeHeaderValue(0, 0);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var range = response.Content.Headers.ContentRange;
            if (response.StatusCode != HttpStatusCode.PartialContent || range?.From != 0 || range.To != 0 || range.Length != size) return false;
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var bytes = new byte[2];
            int count = 0;
            while (count < bytes.Length)
            {
                int read = await stream.ReadAsync(bytes.AsMemory(count), timeout.Token);
                if (read == 0) break;
                count += read;
            }
            return count == 1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException) { return false; }
    }

    private static bool IsValidFileName(string name) =>
        name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name is not "." and not ".." &&
        !name.EndsWith(' ') && !name.EndsWith('.') &&
        !Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase);

    private async Task ReadLinesAsync(StreamReader reader)
    {
        while (await reader.ReadLineAsync() is { } line)
        {
            if (IsDisposed || Disposing) return;
            if (log.TextLength > 60000) log.Clear();
            log.AppendText(line + Environment.NewLine);
            var match = Regex.Match(line, @"\((\d{1,3})%\)");
            if (match.Success && int.TryParse(match.Groups[1].Value, out int value)) { progress.Value = Math.Clamp(value, 0, 100); status.Text = $"正在下载：{value}%"; }
        }
    }

    private void StopDownload()
    {
        stopping = true;
        probeCancellation?.Cancel();
        thunderCancellation?.Cancel();
        if (process is not null && !process.HasExited) process.Kill(entireProcessTree: true);
    }

    private static string ExtractEngine()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("aria2c.exe") ?? throw new InvalidOperationException("缺少下载引擎。");
        using var memory = new MemoryStream(); stream.CopyTo(memory);
        byte[] bytes = memory.ToArray();
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimpleDownloader", hash);
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "aria2c.exe");
        if (!File.Exists(path) || !SHA256.HashData(File.ReadAllBytes(path)).AsSpan().SequenceEqual(SHA256.HashData(bytes)))
            File.WriteAllBytes(path, bytes);
        return path;
    }
}
