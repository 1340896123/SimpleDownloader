namespace SimpleDownloader;

internal sealed class ThunderCredentialsForm : Form
{
    private readonly TextBox appId = new() { Dock = DockStyle.Fill };
    private readonly TextBox loginToken = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true };
    public string AppId => appId.Text.Trim();
    public string LoginToken => loginToken.Text.Trim();

    public ThunderCredentialsForm()
    {
        Text = "迅雷开放 SDK 登录";
        Font = new Font("Microsoft YaHei UI", 10);
        ClientSize = new Size(520, 165);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2, RowCount = 3 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label { Text = "App ID", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        layout.Controls.Add(appId, 1, 0);
        layout.Controls.Add(new Label { Text = "登录 token", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        layout.Controls.Add(loginToken, 1, 1);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(0, 8, 0, 0) };
        var confirm = new Button { Text = "开始", AutoSize = true };
        var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
        confirm.Click += (_, _) => { if (AppId.Length == 0 || LoginToken.Length == 0) MessageBox.Show(this, "请填写 App ID 和登录 token。", Text); else { DialogResult = DialogResult.OK; Close(); } };
        buttons.Controls.Add(confirm); buttons.Controls.Add(cancel);
        layout.Controls.Add(buttons, 1, 2);
        Controls.Add(layout);
        AcceptButton = confirm; CancelButton = cancel;
    }
}
