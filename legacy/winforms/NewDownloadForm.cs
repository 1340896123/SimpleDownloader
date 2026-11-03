using System.Security.Cryptography;

namespace SimpleDownloader;

internal sealed class NewDownloadForm : Form
{
    private readonly TextBox source = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, Dock = DockStyle.Fill, AccessibleName = "下载来源", PlaceholderText = "粘贴下载链接，每行一个；也可选择种子文件" };
    private readonly TextBox destination = new() { Dock = DockStyle.Fill, AccessibleName = "保存位置" };
    private readonly TextBox fileName = new() { Dock = DockStyle.Fill, AccessibleName = "文件名", PlaceholderText = "留空时自动获取；仅限单个普通链接" };
    private readonly CheckBox useProxy = new() { Text = "通过 Cloudflare 代理下载 HTTP / HTTPS", AutoSize = true, AccessibleName = "使用 Cloudflare 代理" };
    private readonly TextBox proxyUrl = new() { Dock = DockStyle.Fill, AccessibleName = "代理地址", PlaceholderText = "https://example.workers.dev" };
    private readonly TextBox proxyToken = new() { Dock = DockStyle.Fill, AccessibleName = "访问口令", UseSystemPasswordChar = true, MaxLength = 1024 };
    private readonly Label error = UiTheme.Label("", 9, color: UiTheme.Error);
    private readonly Label hint = UiTheme.Label("支持 HTTP、HTTPS、FTP、magnet、thunder 和 .torrent", 9, color: UiTheme.Muted);
    private readonly string proxySettingsPath;
    private readonly Button quickConnect = UiTheme.Button("一键获取");
    private readonly Func<IWin32Window, Task<ProxyConnection?>> connectProxy;
    private CancellationTokenSource? connectionCancellation;
    private readonly Action<IReadOnlyList<DownloadItem>> add;
    public string Destination => destination.Text;
    public string InitialSource { set => source.Text = value; }

    public NewDownloadForm(string directory, Action<IReadOnlyList<DownloadItem>> addItems, string? settingsPath = null,
        Func<IWin32Window, Task<ProxyConnection?>>? connector = null)
    {
        add = addItems;
        connectProxy = connector ?? (owner =>
        {
            using var dialog = new CloudflareConnectForm();
            return Task.FromResult(dialog.ShowDialog(owner) == DialogResult.OK ? dialog.Connection : null);
        });
        proxySettingsPath = settingsPath ?? Path.Combine(AppContext.BaseDirectory, "proxy.json");
        Text = "新建下载"; Font = new Font("Microsoft YaHei UI", 10); BackColor = UiTheme.Surface;
        AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(660, 650); MinimumSize = new Size(610, 660);
        StartPosition = FormStartPosition.CenterParent; MinimizeBox = false; MaximizeBox = false;
        destination.Text = directory;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(28, 24, 28, 20), ColumnCount = 2, RowCount = 14 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int row = 0; row < 14; row++) layout.RowStyles.Add(new RowStyle(row == 2 ? SizeType.Percent : SizeType.AutoSize, row == 2 ? 100 : 0));
        void Wide(Control control, int row) { layout.Controls.Add(control, 0, row); layout.SetColumnSpan(control, 2); }
        Wide(UiTheme.Label("添加到下载列表", 19, true), 0);
        var sourceLabel = UiTheme.Label("下载来源 · 每行一个链接"); sourceLabel.Margin = new Padding(0, 18, 0, 8);
        Wide(sourceLabel, 1); Wide(source, 2); source.MinimumSize = new Size(0, 90);
        hint.Margin = new Padding(0, 6, 0, 8); Wide(hint, 3);
        Wide(UiTheme.Label("保存位置"), 4);
        destination.Margin = new Padding(0, 6, 8, 12); layout.Controls.Add(destination, 0, 5);
        var folder = UiTheme.Button("选择目录"); layout.Controls.Add(folder, 1, 5);
        Wide(UiTheme.Label("文件名（可选）"), 6);
        fileName.Margin = new Padding(0, 6, 0, 12); Wide(fileName, 7);
        var tools = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8) };
        var torrent = UiTheme.Button("选择种子"); tools.Controls.Add(torrent);
        useProxy.Margin = new Padding(12, 8, 8, 0); tools.Controls.Add(useProxy); tools.Controls.Add(quickConnect); Wide(tools, 8);
        var proxyLayout = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        proxyLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88)); proxyLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        proxyLayout.Controls.Add(UiTheme.Label("代理地址", 9), 0, 0); proxyLayout.Controls.Add(proxyUrl, 1, 0);
        proxyLayout.Controls.Add(UiTheme.Label("访问口令", 9), 0, 1); proxyLayout.Controls.Add(proxyToken, 1, 1); Wide(proxyLayout, 9);
        error.MaximumSize = new Size(590, 0); error.Margin = new Padding(0, 10, 0, 8); Wide(error, 10);
        var note = UiTheme.Label("任务加入后自动开始，超出并行上限的任务会排队。", 9, color: UiTheme.Muted);
        note.Margin = new Padding(0, 4, 0, 16); Wide(note, 11);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, AutoSize = true };
        var submit = UiTheme.Button("添加下载", true); var cancel = UiTheme.Button("取消");
        cancel.DialogResult = DialogResult.Cancel; actions.Controls.Add(submit); actions.Controls.Add(cancel); Wide(actions, 12);
        Controls.Add(layout); CancelButton = cancel;
        folder.Click += (_, _) => { using var dialog = new FolderBrowserDialog { SelectedPath = destination.Text }; if (dialog.ShowDialog(this) == DialogResult.OK) destination.Text = dialog.SelectedPath; };
        torrent.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "种子文件 (*.torrent)|*.torrent", CheckFileExists = true, Multiselect = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) source.Text = string.Join(Environment.NewLine, dialog.FileNames);
        };
        source.TextChanged += (_, _) => RefreshInputs();
        useProxy.CheckedChanged += (_, _) => RefreshInputs();
        submit.Click += (_, _) => Submit();
        quickConnect.Click += async (_, _) => await QuickConnectAsync();
        FormClosing += (_, _) => connectionCancellation?.Cancel();
        Shown += (_, _) => source.Focus();
        LoadProxySettings(settingsPath is null); RefreshInputs();
    }

    private async Task QuickConnectAsync()
    {
        if (connectionCancellation is not null) return;
        using var current = new CancellationTokenSource(); connectionCancellation = current;
        quickConnect.Enabled = false; quickConnect.Text = "连接中…"; error.Text = "";
        try
        {
            ProxyConnection? connection = null;
            if (proxyUrl.Text.Trim().Length > 0 && proxyToken.Text.Length > 0)
            {
                var entered = new ProxyConnection(proxyUrl.Text.Trim(), proxyToken.Text);
                if (await CloudflareProxySetup.VerifyAsync(entered, current.Token)) connection = entered;
            }
            connection ??= await connectProxy(this);
            if (connection is null || IsDisposed || current.IsCancellationRequested) return;
            proxyUrl.Text = connection.Url; proxyToken.Text = connection.Token; useProxy.Checked = connection.Verified;
            ProxySettingsStore.Save(proxySettingsPath, connection.Url, connection.Token);
            error.ForeColor = connection.Verified ? UiTheme.Primary : UiTheme.Warning;
            error.Text = connection.Verified ? "代理已连接，地址和口令已自动填写并保存。" : "地址和口令已获取，但当前网络未能连通。请检查网络或绑定自定义域名后启用代理。";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidOperationException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        { if (!IsDisposed) { error.ForeColor = UiTheme.Error; error.Text = "代理配置未完成：" + ex.Message; } }
        finally
        {
            connectionCancellation = null;
            if (!IsDisposed) { quickConnect.Enabled = true; quickConnect.Text = "一键获取"; }
        }
    }

    private string[] Sources => source.Lines.Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();

    private void RefreshInputs()
    {
        var inputs = Sources;
        DownloadSource? parsed = null;
        if (inputs.Length == 1) { try { parsed = DownloadSource.Parse(inputs[0]); } catch (ArgumentException) { } }
        fileName.Enabled = inputs.Length <= 1 && parsed?.IsBt != true;
        proxyUrl.Enabled = proxyToken.Enabled = useProxy.Checked;
        hint.Text = inputs.Length > 1 ? $"已识别 {inputs.Length} 个来源；批量任务自动获取文件名。" : "支持 HTTP、HTTPS、FTP、magnet、thunder 和 .torrent";
    }

    private void Submit()
    {
        error.Text = ""; error.ForeColor = UiTheme.Error;
        try
        {
            string[] inputs = Sources;
            if (inputs.Length == 0) { source.Focus(); throw new ArgumentException("请填写下载链接或选择种子文件。"); }
            if (inputs.Length > 200) throw new ArgumentException("一次最多添加 200 个任务，请分批添加。");
            if (string.IsNullOrWhiteSpace(destination.Text)) { destination.Focus(); throw new ArgumentException("请选择保存位置。"); }
            string directory = Path.GetFullPath(destination.Text.Trim());
            bool hasHttp = inputs.Any(input => { try { return DownloadSource.Parse(input).IsHttp; } catch (ArgumentException) { return false; } });
            if (useProxy.Checked && hasHttp)
            {
                if (!Uri.TryCreate(proxyUrl.Text.Trim(), UriKind.Absolute, out var endpoint) || endpoint.Scheme != "https" || endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 || endpoint.AbsolutePath != "/")
                { proxyUrl.Focus(); throw new ArgumentException("请输入 Worker 的 HTTPS 根地址，例如 https://example.workers.dev。"); }
                if (string.IsNullOrWhiteSpace(proxyToken.Text) || proxyToken.Text.Any(c => c < 33 || c > 126))
                { proxyToken.Focus(); throw new ArgumentException("请输入有效的 Worker 访问口令。"); }
            }
            var items = new List<DownloadItem>();
            for (int index = 0; index < inputs.Length; index++)
            {
                DownloadSource parsed;
                try { parsed = DownloadSource.Parse(inputs[index], fileName.Enabled ? fileName.Text : ""); }
                catch (ArgumentException ex) { source.Focus(); throw new ArgumentException($"第 {index + 1} 行：{ex.Message}"); }
                bool proxy = parsed.IsHttp && useProxy.Checked;
                if (proxy && new Uri(parsed.Value).UserInfo.Length != 0) throw new ArgumentException($"第 {index + 1} 行：代理不支持含用户名密码的链接。");
                string name = parsed.IsTorrent ? TorrentManifest.Read(parsed.Value, directory).Name : parsed.IsMagnet ? MagnetName(parsed.Value) : parsed.FileName;
                items.Add(new DownloadItem { Name = name, Request = new(parsed.Value, directory, "", FileName: parsed.FileName,
                    ProxyUrl: proxy ? proxyUrl.Text.Trim() : "", ProxyToken: proxy ? proxyToken.Text : "") });
            }
            add(items);
            try { ProxySettingsStore.Save(proxySettingsPath, proxyUrl.Text.Trim(), proxyToken.Text); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            { MessageBox.Show(this, "任务已添加，但代理设置未能保存：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            DialogResult = DialogResult.OK; Close();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException or BencodeNET.Exceptions.BencodeException or OverflowException)
        { error.Text = ex.Message; }
    }

    private static string MagnetName(string value)
    {
        foreach (string pair in new Uri(value).Query.TrimStart('?').Split('&'))
        {
            if (pair.StartsWith("dn=")) return Uri.UnescapeDataString(pair[3..].Replace("+", " "));
        }
        return "磁力资源 · " + TorrentManifest.MagnetHash(value)[..12];
    }

    private void LoadProxySettings(bool allowLegacy)
    {
        string legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimpleDownloader", "proxy.json");
        string path = File.Exists(proxySettingsPath) || !allowLegacy ? proxySettingsPath : legacy;
        if (!File.Exists(path)) return;
        try
        {
            var settings = ProxySettingsStore.Load(path);
            proxyUrl.Text = settings.Url; proxyToken.Text = settings.Token;
            useProxy.Checked = settings.Url.Length > 0 && settings.Token.Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Text.Json.JsonException or FormatException or CryptographicException or KeyNotFoundException or InvalidOperationException)
        { error.Text = "无法读取代理配置，请重新填写。"; }
    }
}
