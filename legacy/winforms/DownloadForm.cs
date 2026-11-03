using System.Diagnostics;

namespace SimpleDownloader;

internal sealed class DownloadForm : Form
{
    private readonly DownloadQueue queue = new();
    private readonly DownloadListView list = new() { Dock = DockStyle.Fill };
    private readonly TextBox search = new() { Dock = DockStyle.Fill, PlaceholderText = "搜索文件名或下载链接", AccessibleName = "搜索下载任务" };
    private readonly NumericUpDown parallel = new() { Minimum = 1, Maximum = 8, Value = 3, Width = 56, AccessibleName = "同时下载任务数" };
    private readonly Label heading = UiTheme.Label("全部任务", 23, true);
    private readonly Label subtitle = UiTheme.Label("集中管理下载，每个任务都有自己的进度。", 9, color: UiTheme.Muted);
    private readonly Label summary = UiTheme.Label("", 10, color: UiTheme.Muted);
    private readonly Label emptyTitle = UiTheme.Label("还没有下载任务", 18, true);
    private readonly Label emptyHint = UiTheme.Label("点击「新建下载」，添加链接或种子文件。", 10, color: UiTheme.Muted);
    private readonly Panel empty = new() { Dock = DockStyle.Fill, BackColor = UiTheme.Surface };
    private readonly Label detailsTitle = UiTheme.Label("任务详情", 10, true);
    private readonly TextBox details = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = UiTheme.Surface, ScrollBars = ScrollBars.Vertical, AccessibleName = "任务详情" };
    private readonly Label notice = UiTheme.Label("", 9, color: UiTheme.Error);
    private readonly Button pause = UiTheme.Button("暂停任务");
    private readonly Button resume = UiTheme.Button("继续下载");
    private readonly Button remove = UiTheme.Button("移除记录");
    private readonly Button openFolder = UiTheme.Button("打开目录");
    private readonly Button pauseAll = UiTheme.Button("全部暂停");
    private readonly Button resumeAll = UiTheme.Button("全部继续");
    private readonly Button clear = UiTheme.Button("清理已完成");
    private readonly List<Button> navigation = new();
    private readonly System.Windows.Forms.Timer repaint = new() { Interval = 300 };
    private readonly System.Windows.Forms.Timer save = new() { Interval = 2000 };
    private readonly string statePath;
    private string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    private int filter;
    private bool dirty = true, saveDirty, closing, shutdownComplete, rebuilding;
    private DownloadItem? Selected => list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag as DownloadItem : null;

    public DownloadForm() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimpleDownloader", "downloads.json")) { }

    internal DownloadForm(string historyPath)
    {
        statePath = historyPath;
        Text = "简易下载器 · 下载管理"; Font = new Font("Microsoft YaHei UI", 10);
        BackColor = UiTheme.Background; ForeColor = UiTheme.Ink; AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1180, 790); MinimumSize = new Size(1000, 730); StartPosition = FormStartPosition.CenterScreen;
        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 204)); shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.Controls.Add(BuildSidebar(), 0, 0); shell.Controls.Add(BuildContent(), 1, 0); Controls.Add(shell);
        if (File.Exists(statePath))
        {
            try
            {
                var snapshot = DownloadQueueStore.Load(statePath);
                queue.Restore(snapshot.Items); queue.MaxParallel = snapshot.MaxParallel; parallel.Value = queue.MaxParallel;
                directory = queue.Items.LastOrDefault()?.Request.Directory ?? directory;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException or FormatException or ArgumentException)
            {
                try
                {
                    File.Copy(statePath, statePath + ".unreadable-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
                    notice.Text = "无法读取旧下载列表，已保留备份。新任务将正常保存。";
                }
                catch (Exception backupError) when (backupError is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                { notice.Text = "无法读取或备份旧列表，当前任务暂不能保存：" + ex.Message; saveBlocked = true; }
            }
        }
        queue.Changed += () => { dirty = true; saveDirty = true; };
        parallel.ValueChanged += (_, _) => { queue.MaxParallel = (int)parallel.Value; subtitle.Text = "降低并行数后，正在下载的任务会继续；新任务按新上限启动。"; };
        search.TextChanged += (_, _) => { dirty = true; RefreshView(); };
        list.SelectedIndexChanged += (_, _) => { if (!rebuilding) RefreshDetails(); };
        list.DoubleClick += (_, _) => { if (Selected is { CanResume: true } item) queue.Resume(item); };
        list.Resize += (_, _) => { if (IsHandleCreated) BeginInvoke((Action)ResizeColumns); };
        pause.Click += (_, _) => { if (Selected is { } item) queue.Pause(item); };
        resume.Click += (_, _) => { if (Selected is { } item) queue.Resume(item); };
        remove.Click += (_, _) => { if (Selected is { } item) queue.Remove(item); };
        openFolder.Click += (_, _) => OpenDirectory();
        pauseAll.Click += (_, _) => queue.PauseAll(); resumeAll.Click += (_, _) => queue.ResumeAll();
        clear.Click += (_, _) => queue.ClearCompleted();
        repaint.Tick += (_, _) => { if (dirty) RefreshView(); };
        save.Tick += (_, _) => { if (saveDirty) SaveHistory(); };
        Shown += (_, _) => { ResizeColumns(); RefreshView(); repaint.Start(); save.Start(); };
        FormClosing += CloseFormAsync;
        FormClosed += (_, _) => { repaint.Dispose(); save.Dispose(); };
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.N) { e.SuppressKeyPress = true; NewDownload(); }
            if (e.Control && e.KeyCode == Keys.F) { e.SuppressKeyPress = true; search.Focus(); }
            if (e.KeyCode == Keys.Delete && list.Focused && Selected is { IsActive: false } item) queue.Remove(item);
        };
    }

    private Control BuildSidebar()
    {
        var sidebar = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = UiTheme.Surface, Padding = new Padding(20, 30, 16, 24), ColumnCount = 1, RowCount = 9 };
        sidebar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 9; i++) sidebar.RowStyles.Add(new RowStyle(i == 7 ? SizeType.Percent : SizeType.AutoSize, i == 7 ? 100 : 0));
        var brand = UiTheme.Label("简易下载器", 17, true); brand.Margin = new Padding(0, 0, 0, 4); sidebar.Controls.Add(brand, 0, 0);
        var caption = UiTheme.Label("SIMPLE DOWNLOADER", 8, color: UiTheme.Muted); caption.Margin = new Padding(0, 0, 0, 44); sidebar.Controls.Add(caption, 0, 1);
        string[] names = { "全部任务", "正在下载", "等待 / 暂停", "已完成", "下载失败" };
        for (int index = 0; index < names.Length; index++)
        {
            int selected = index;
            var button = UiTheme.Button(names[index]); button.Dock = DockStyle.Top; button.Height = 46; button.AutoSize = false;
            button.Margin = new Padding(0, 0, 0, 8); button.TextAlign = ContentAlignment.MiddleLeft;
            button.FlatAppearance.BorderSize = 0; button.Click += (_, _) => { filter = selected; heading.Text = names[selected]; dirty = true; RefreshView(); };
            navigation.Add(button); sidebar.Controls.Add(button, 0, index + 2);
        }
        var footer = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
        var update = UiTheme.Button("检查更新"); update.Margin = new Padding(0, 12, 0, 8);
        update.Click += (_, _) => { if (!closing) { using var dialog = new UpdateForm(); dialog.ShowDialog(this); } };
        footer.Controls.Add(update);
        var foot = UiTheme.Label($"v{UpdateClient.CurrentVersion} · 迅雷下载引擎\n支持磁力与种子 · 无需登录", 9, color: UiTheme.Muted);
        foot.Margin = new Padding(0, 4, 0, 0); footer.Controls.Add(foot); sidebar.Controls.Add(footer, 0, 8);
        return sidebar;
    }

    private Control BuildContent()
    {
        var content = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(28, 28, 28, 20), ColumnCount = 1, RowCount = 7 };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (float height in new[] { 76f, 72f, 54f }) content.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 190));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 30)); content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var titles = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        titles.Controls.Add(heading); subtitle.Margin = new Padding(0, 6, 0, 0); titles.Controls.Add(subtitle);
        var add = UiTheme.Button("+ 新建下载", true); add.AccessibleName = "新建下载"; add.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        add.Margin = new Padding(0, 6, 0, 0); add.Click += (_, _) => NewDownload();
        header.Controls.Add(titles, 0, 0); header.Controls.Add(add, 1, 0); content.Controls.Add(header, 0, 0);
        var stats = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = UiTheme.PrimarySoft, Padding = new Padding(18, 10, 14, 10), ColumnCount = 2, Margin = new Padding(0, 2, 0, 14) };
        stats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); stats.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        stats.Controls.Add(summary, 0, 0);
        var limit = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false, Margin = Padding.Empty };
        var label = UiTheme.Label("同时下载", 9); label.Margin = new Padding(0, 5, 8, 0); limit.Controls.Add(label); limit.Controls.Add(parallel);
        stats.Controls.Add(limit, 1, 0); content.Controls.Add(stats, 0, 1);
        var toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0, 0, 0, 12) };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var batch = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        batch.Controls.Add(resumeAll); batch.Controls.Add(pauseAll); batch.Controls.Add(clear);
        toolbar.Controls.Add(batch, 0, 0); search.Margin = new Padding(12, 5, 0, 0); toolbar.Controls.Add(search, 1, 0); content.Controls.Add(toolbar, 0, 2);
        var listHost = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Surface, Padding = new Padding(1), Margin = Padding.Empty };
        listHost.Controls.Add(list); listHost.Controls.Add(empty);
        empty.Controls.Add(emptyTitle); empty.Controls.Add(emptyHint);
        void PositionEmpty()
        {
            emptyTitle.Location = new Point(Math.Max(12, (empty.Width - emptyTitle.Width) / 2), Math.Max(28, empty.Height / 2 - 36));
            emptyHint.Location = new Point(Math.Max(12, (empty.Width - emptyHint.Width) / 2), emptyTitle.Bottom + 14);
        }
        empty.Resize += (_, _) => PositionEmpty(); emptyTitle.TextChanged += (_, _) => PositionEmpty(); emptyHint.TextChanged += (_, _) => PositionEmpty();
        content.Controls.Add(listHost, 0, 3);
        var detailHost = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = UiTheme.Surface, Padding = new Padding(18, 14, 18, 12), Margin = new Padding(0, 14, 0, 0) };
        detailHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); detailHost.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        detailHost.RowStyles.Add(new RowStyle(SizeType.Absolute, 44)); detailHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        detailHost.Controls.Add(detailsTitle, 0, 0);
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
        actions.Controls.Add(resume); actions.Controls.Add(pause); actions.Controls.Add(openFolder); actions.Controls.Add(remove);
        detailHost.Controls.Add(actions, 1, 0); detailHost.Controls.Add(details, 0, 1); detailHost.SetColumnSpan(details, 2);
        content.Controls.Add(detailHost, 0, 4);
        var footer = UiTheme.Label("暂停会保留下载文件  ·  移除仅删除列表记录  ·  Ctrl+N 新建下载", 9, color: UiTheme.Muted);
        footer.Margin = new Padding(0, 10, 0, 0); content.Controls.Add(footer, 0, 5);
        notice.MaximumSize = new Size(850, 0); content.Controls.Add(notice, 0, 6);
        return content;
    }

    private void NewDownload()
    {
        if (closing) return;
        using var dialog = new NewDownloadForm(directory, queue.AddRange);
        if (dialog.ShowDialog(this) == DialogResult.OK) { directory = dialog.Destination; dirty = true; RefreshView(); SaveHistory(); }
    }

    private bool Matches(DownloadItem item) => filter switch
    {
        1 => item.IsActive, 2 => item.Status is DownloadStatus.Paused or DownloadStatus.Queued,
        3 => item.Status == DownloadStatus.Completed, 4 => item.Status == DownloadStatus.Failed, _ => true
    };

    private void RefreshView()
    {
        dirty = false;
        int active = queue.Items.Count(i => i.IsActive), waiting = queue.Items.Count(i => i.Status == DownloadStatus.Queued);
        ulong speed = queue.Items.Where(i => i.Status == DownloadStatus.Running).Aggregate(0UL, (total, item) => total + item.Progress.Speed);
        summary.Text = $"{active} 个下载中   /   {waiting} 个等待中      总速度 {UiTheme.Bytes(speed)}/s";
        int[] counts = { queue.Items.Count, active, queue.Items.Count(i => i.Status is DownloadStatus.Queued or DownloadStatus.Paused), queue.Items.Count(i => i.Status == DownloadStatus.Completed), queue.Items.Count(i => i.Status == DownloadStatus.Failed) };
        string[] names = { "全部任务", "正在下载", "等待 / 暂停", "已完成", "下载失败" };
        for (int i = 0; i < navigation.Count; i++)
        {
            navigation[i].Text = $"{names[i]}    {counts[i]}";
            navigation[i].BackColor = i == filter ? UiTheme.PrimarySoft : UiTheme.Surface;
            navigation[i].ForeColor = i == filter ? UiTheme.Primary : UiTheme.Muted;
            navigation[i].AccessibleDescription = i == filter ? "当前分类" : "切换任务分类";
        }
        string query = search.Text.Trim();
        var visible = queue.Items.Where(Matches).Where(i => query.Length == 0 || i.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || i.Request.Source.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        var selected = Selected?.Id;
        bool sameRows = list.Items.Count == visible.Length && list.Items.Cast<ListViewItem>().Select(i => ((DownloadItem)i.Tag!).Id).SequenceEqual(visible.Select(i => i.Id));
        rebuilding = true; list.BeginUpdate();
        if (!sameRows)
        {
            list.Items.Clear();
            foreach (var item in visible)
            {
                var row = new ListViewItem(new[] { item.Name, "", "", "", "" }) { Tag = item };
                list.Items.Add(row);
                if (item.Id == selected) row.Selected = true;
            }
            if (list.SelectedItems.Count == 0 && list.Items.Count > 0) list.Items[0].Selected = true;
        }
        foreach (ListViewItem row in list.Items)
        {
            var item = (DownloadItem)row.Tag!;
            string[] values = { item.Name, item.StatusText, item.Progress.Total > 0 || item.Status == DownloadStatus.Completed ? $"{item.Percent:0.0}%" : "大小未知",
                item.Status == DownloadStatus.Running ? UiTheme.Bytes(item.Progress.Speed) + "/s" : "—", item.Progress.Total > 0 ? UiTheme.Bytes(item.Progress.Total) : "大小未知" };
            for (int i = 0; i < values.Length; i++) if (row.SubItems[i].Text != values[i]) row.SubItems[i].Text = values[i];
            row.ToolTipText = item.Error.Length > 0 ? item.Error : item.Name + "\n" + item.Request.Directory + "\n" + values[2] + " · " + values[4];
        }
        list.EndUpdate(); rebuilding = false;
        empty.Visible = visible.Length == 0; if (empty.Visible) empty.BringToFront();
        emptyTitle.Text = queue.Items.Count == 0 ? "还没有下载任务" : query.Length > 0 ? "没有找到匹配任务" : "这个分类还没有任务";
        emptyHint.Text = queue.Items.Count == 0 ? "点击「新建下载」，添加链接或种子文件。" : query.Length > 0 ? "试试其他文件名，或清空搜索内容。" : "切换到「全部任务」查看下载列表。";
        pauseAll.Enabled = queue.Items.Any(i => i.Status is DownloadStatus.Running or DownloadStatus.Queued);
        resumeAll.Enabled = queue.Items.Any(i => i.CanResume); clear.Enabled = counts[3] > 0;
        RefreshDetails(); list.Invalidate();
    }

    private void RefreshDetails()
    {
        var item = Selected;
        pause.Enabled = item?.Status is DownloadStatus.Running or DownloadStatus.Queued;
        resume.Enabled = item?.CanResume == true; resume.Text = item?.Status == DownloadStatus.Failed ? "重试下载" : "继续下载";
        remove.Enabled = item is { IsActive: false }; openFolder.Enabled = item is not null;
        detailsTitle.Text = item is null ? "任务详情" : item.StatusText;
        string text = item is null ? "选择一个任务，查看保存位置、连接和流量信息。" :
            $"文件：{item.Name}\r\n保存：{item.Request.Directory}\r\n" +
            (item.Error.Length > 0 ? "失败原因：" + item.Error : $"{item.Progress.Stage} · {UiTheme.Bytes(item.Progress.Downloaded)} / {(item.Progress.Total > 0 ? UiTheme.Bytes(item.Progress.Total) : "大小未知")} · 连接 {item.Progress.Peers}") +
            $"\r\n本次 P2P 接收：{(item.Progress.P2PBytes is ulong bytes ? UiTheme.Bytes(bytes) : "统计暂不可用")}（{UiTheme.Bytes(item.Progress.P2PSpeed)}/s） · 其他来源：{UiTheme.Bytes(item.Progress.OtherBytes ?? 0)}\r\n来源：{item.Request.Source}";
        if (details.Text != text) details.Text = text;
    }

    private void ResizeColumns()
    {
        int available = list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
        if (available < 500) return;
        float scale = DeviceDpi / 96f;
        int[] fixedWidths = { (int)(96 * scale), (int)(150 * scale), (int)(110 * scale), (int)(134 * scale) };
        list.Columns[0].Width = Math.Max((int)(150 * scale), available - fixedWidths.Sum());
        for (int i = 0; i < fixedWidths.Length; i++) list.Columns[i + 1].Width = fixedWidths[i];
    }

    private void OpenDirectory()
    {
        if (Selected is not { } item) return;
        try
        {
            if (!Directory.Exists(item.Request.Directory)) { notice.Text = "保存目录尚未创建，下载开始后可打开。"; return; }
            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true, ArgumentList = { item.Request.Directory } });
            notice.Text = "";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { notice.Text = ex.Message; }
    }

    private bool saveBlocked;
    private void SaveHistory()
    {
        if (saveBlocked) return;
        try { DownloadQueueStore.Save(statePath, queue); saveDirty = false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or System.Security.SecurityException)
        { notice.Text = "下载列表保存失败：" + ex.Message; }
    }

    private async void CloseFormAsync(object? sender, FormClosingEventArgs e)
    {
        if (shutdownComplete) return;
        e.Cancel = true;
        if (closing) return;
        closing = true; Enabled = false; repaint.Stop(); save.Stop();
        Text = "正在保存并暂停下载…";
        await queue.ShutdownAsync(); SaveHistory(); shutdownComplete = true; Close();
    }
}
