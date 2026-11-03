using System.Diagnostics;

namespace SimpleDownloader;

internal sealed class CloudflareConnectForm : Form
{
    private readonly Label status = UiTheme.Label("正在准备连接…", 11);
    private readonly TextBox explanation = new() { Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, BackColor = UiTheme.Surface, AccessibleName = "代理连接说明" };
    private readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, Height = 6, AccessibleName = "代理连接进度" };
    private readonly ComboBox accounts = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Visible = false, AccessibleName = "Cloudflare 账户" };
    private readonly Button confirm = UiTheme.Button("使用此账户", true);
    private readonly Button retry = UiTheme.Button("重试连接", true);
    private readonly Button cancel = UiTheme.Button("取消");
    private CancellationTokenSource cancellation = new();
    private readonly Func<IProgress<string>, Func<IReadOnlyList<CloudflareAccount>, Task<CloudflareAccount>>, CancellationToken, Task<ProxyConnection>> connect;
    private TaskCompletionSource<CloudflareAccount>? accountChoice;
    private bool busy;
    public ProxyConnection? Connection { get; private set; }

    public CloudflareConnectForm(Func<IProgress<string>, Func<IReadOnlyList<CloudflareAccount>, Task<CloudflareAccount>>, CancellationToken, Task<ProxyConnection>>? connector = null)
    {
        connect = connector ?? new CloudflareProxySetup().ConnectAsync;
        Text = "连接 Cloudflare 代理"; Font = new Font("Microsoft YaHei UI", 10); BackColor = UiTheme.Surface;
        AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(580, 460); MinimumSize = new Size(570, 460);
        StartPosition = FormStartPosition.CenterParent; MinimizeBox = false; MaximizeBox = false;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(28), ColumnCount = 1, RowCount = 8 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (float height in new[] { 48f, 70f, 44f, 16f, 36f }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.Controls.Add(UiTheme.Label("连接你的 Cloudflare", 19, true), 0, 0);
        var description = UiTheme.Label("首次需要在浏览器登录并授权。\n程序会自动创建专用代理并生成访问口令。", 10, color: UiTheme.Muted);
        layout.Controls.Add(description, 0, 1);
        status.AutoSize = false; status.Dock = DockStyle.Fill; layout.Controls.Add(status, 0, 2); layout.Controls.Add(progress, 0, 3); layout.Controls.Add(accounts, 0, 4);
        layout.Controls.Add(explanation, 0, 5);
        var dashboard = new LinkLabel { Text = "打开 Cloudflare 控制台", AutoSize = true, LinkColor = UiTheme.Primary, AccessibleName = "打开 Cloudflare 控制台" };
        dashboard.LinkClicked += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("https://dash.cloudflare.com/") { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { explanation.Text = "无法打开默认浏览器，请手动访问 https://dash.cloudflare.com/"; }
        };
        layout.Controls.Add(dashboard, 0, 6);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        actions.Controls.Add(cancel); actions.Controls.Add(retry); actions.Controls.Add(confirm); layout.Controls.Add(actions, 0, 7);
        confirm.Visible = retry.Visible = false; Controls.Add(layout); CancelButton = cancel;
        confirm.Click += (_, _) => { if (accounts.SelectedItem is CloudflareAccount account) accountChoice?.TrySetResult(account); };
        cancel.Click += (_, _) => { if (busy) cancellation.Cancel(); else Close(); };
        retry.Click += async (_, _) => await ConnectAsync();
        Shown += async (_, _) => await ConnectAsync();
        FormClosing += (_, e) => { if (busy) { e.Cancel = true; cancellation.Cancel(); cancel.Enabled = false; status.Text = "正在取消连接…"; } };
        FormClosed += (_, _) => cancellation.Dispose();
    }

    private async Task ConnectAsync()
    {
        if (busy) return;
        cancellation.Dispose(); cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        busy = true; retry.Visible = false; explanation.Clear(); status.ForeColor = UiTheme.Ink; progress.Style = ProgressBarStyle.Marquee;
        try
        {
            Connection = await connect(new Progress<string>(message => { if (!IsDisposed && busy) status.Text = message; }), ChooseAccountAsync, cancellation.Token);
            busy = false; DialogResult = DialogResult.OK; Close();
        }
        catch (OperationCanceledException) { busy = false; DialogResult = DialogResult.Cancel; Close(); }
        catch (Exception ex)
        {
            status.Text = "暂时未能连接"; status.ForeColor = UiTheme.Error; explanation.Text = ex.Message;
            progress.Style = ProgressBarStyle.Blocks; progress.Value = 0; retry.Visible = true;
        }
        finally { busy = false; accounts.Visible = confirm.Visible = false; }
    }

    private async Task<CloudflareAccount> ChooseAccountAsync(IReadOnlyList<CloudflareAccount> choices)
    {
        status.Text = "请选择要创建代理的 Cloudflare 账户";
        accounts.Items.Clear(); accounts.Items.AddRange(choices.Cast<object>().ToArray()); accounts.SelectedIndex = 0;
        accounts.Visible = confirm.Visible = true; progress.Style = ProgressBarStyle.Blocks;
        accountChoice = new TaskCompletionSource<CloudflareAccount>(TaskCreationOptions.RunContinuationsAsynchronously);
        accounts.Focus();
        var result = await accountChoice.Task.WaitAsync(cancellation.Token);
        accounts.Visible = confirm.Visible = false; progress.Style = ProgressBarStyle.Marquee;
        return result;
    }
}
