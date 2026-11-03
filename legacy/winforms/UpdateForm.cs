using System.Diagnostics;

namespace SimpleDownloader;

internal sealed class UpdateForm : Form
{
    private readonly Label status = UiTheme.Label("正在检查更新…", 18, true);
    private readonly Label description = UiTheme.Label("正在连接官网，请稍候。", 10, color: UiTheme.Muted);
    private readonly TextBox notes = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None, BackColor = UiTheme.Background, AccessibleName = "版本说明" };
    private readonly Button retry = UiTheme.Button("重新检查");
    private readonly Button download = UiTheme.Button("在浏览器中下载", true);
    private readonly CancellationTokenSource lifetime = new();
    private readonly Func<CancellationToken, Task<UpdateResult>> check;
    private readonly Action<Uri> openBrowser;
    private AppRelease? available;
    private bool busy;

    internal UpdateForm(Func<CancellationToken, Task<UpdateResult>>? check = null, Action<Uri>? openBrowser = null)
    {
        this.check = check ?? new UpdateClient().CheckAsync;
        this.openBrowser = openBrowser ?? (uri => Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }));
        Text = "检查更新 · 简易下载器"; Font = new Font("Microsoft YaHei UI", 10);
        ForeColor = UiTheme.Ink; BackColor = UiTheme.Surface; AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(570, 410); MinimumSize = new Size(570, 410); StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false; MinimizeBox = false; MaximizeBox = false;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(28) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var height in new[] { 36f, 50f, 38f }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        status.AccessibleName = "更新状态"; status.Margin = Padding.Empty; layout.Controls.Add(status, 0, 0);
        description.AccessibleName = "更新提示"; description.MaximumSize = new Size(510, 0); layout.Controls.Add(description, 0, 1);
        layout.Controls.Add(UiTheme.Label($"当前版本  v{UpdateClient.CurrentVersion}", 10, color: UiTheme.Muted), 0, 2);
        notes.Margin = new Padding(0, 8, 0, 18); notes.Padding = new Padding(8); layout.Controls.Add(notes, 0, 3);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.RightToLeft };
        var close = UiTheme.Button("关闭"); close.Click += (_, _) => Close();
        actions.Controls.Add(close); actions.Controls.Add(download); actions.Controls.Add(retry);
        layout.Controls.Add(actions, 0, 4);
        Controls.Add(layout); CancelButton = close; AcceptButton = retry;
        retry.Click += async (_, _) => await CheckAsync();
        download.Click += (_, _) => OpenDownload();
        Shown += async (_, _) => await CheckAsync();
        FormClosing += (_, _) => lifetime.Cancel();
        FormClosed += (_, _) => lifetime.Dispose();
        download.Visible = false;
    }

    private async Task CheckAsync()
    {
        if (busy || IsDisposed) return;
        busy = true; available = null; retry.Enabled = false; download.Visible = false;
        status.Text = "正在检查更新…"; status.ForeColor = UiTheme.Ink;
        description.Text = "正在连接官网，请稍候。"; notes.Clear();
        try
        {
            var result = await check(lifetime.Token);
            if (IsDisposed || lifetime.IsCancellationRequested) return;
            if (result.IsNewer)
            {
                available = result.Release;
                status.Text = $"发现新版本  v{available.Version}"; status.ForeColor = UiTheme.Primary;
                description.Text = $"发布于 {available.Date:yyyy-MM-dd} · Windows x64\n下载后请关闭本程序，再运行安装包完成更新。";
                notes.Text = string.Join("\r\n\r\n", available.Notes);
                download.Visible = true;
            }
            else
            {
                status.Text = "已是最新版本"; status.ForeColor = UiTheme.Primary;
                description.Text = "当前版本已包含官网发布的最新功能。";
                notes.Text = "你可以继续使用下载器。";
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException or OperationCanceledException)
        {
            if (IsDisposed) return;
            status.Text = "暂时无法检查更新"; status.ForeColor = UiTheme.Error;
            description.Text = ex is InvalidDataException ? "官网更新信息暂时不可用，请稍后重试。" : "请检查网络连接，然后点击「重新检查」。";
            notes.Text = "现有下载任务不受影响。";
        }
        finally
        {
            busy = false;
            if (!IsDisposed) retry.Enabled = true;
        }
    }

    private void OpenDownload()
    {
        if (available is null) return;
        try { openBrowser(available.DownloadUrl); description.Text = "已打开浏览器。下载后请关闭本程序，再运行安装包。"; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        { description.Text = "无法打开浏览器，请前往 sdown.123756.xyz 下载新版。"; }
    }
}
