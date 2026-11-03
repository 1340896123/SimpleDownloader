namespace SimpleDownloader;

internal static class UiTheme
{
    public static readonly Color Background = ColorTranslator.FromHtml("#F5F7F9");
    public static readonly Color Surface = Color.White;
    public static readonly Color Ink = ColorTranslator.FromHtml("#182C35");
    public static readonly Color Muted = ColorTranslator.FromHtml("#566873");
    public static readonly Color Border = ColorTranslator.FromHtml("#DCE4E8");
    public static readonly Color Primary = ColorTranslator.FromHtml("#087F75");
    public static readonly Color PrimarySoft = ColorTranslator.FromHtml("#E5F3EF");
    public static readonly Color Error = ColorTranslator.FromHtml("#B83232");
    public static readonly Color Warning = ColorTranslator.FromHtml("#986400");

    public static Button Button(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text, AccessibleName = text, AutoSize = true, MinimumSize = new Size(88, 38),
            Padding = new Padding(12, 4, 12, 4), FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Primary : Surface, ForeColor = primary ? Color.White : Ink,
            Cursor = Cursors.Hand, Margin = new Padding(0, 0, 8, 0), UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderSize = primary ? 0 : 1;
        button.FlatAppearance.BorderColor = Border;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(6, 104, 96) : PrimarySoft;
        button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(5, 87, 80) : Border;
        button.EnabledChanged += (_, _) =>
        {
            button.BackColor = button.Enabled ? primary ? Primary : Surface : Background;
            button.ForeColor = button.Enabled ? primary ? Color.White : Ink : Color.FromArgb(140, 152, 158);
        };
        return button;
    }

    public static Label Label(string text, float size = 10, bool bold = false, Color? color = null) => new()
    {
        Text = text, AutoSize = true, ForeColor = color ?? Ink,
        Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
        Margin = Padding.Empty, Anchor = AnchorStyles.Left
    };

    public static string Bytes(ulong value)
    {
        string[] units = { "B", "KiB", "MiB", "GiB", "TiB" };
        double size = value; int unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return $"{size:0.##} {units[unit]}";
    }
}

internal sealed class DownloadListView : ListView
{
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ScaleRows(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); ScaleRows(); }
    private void ScaleRows()
    {
        if (SmallImageList is not null) SmallImageList.ImageSize = new Size(1, (int)(66 * DeviceDpi / 96f));
    }

    public DownloadListView()
    {
        DoubleBuffered = true; View = View.Details; FullRowSelect = true; HideSelection = false;
        MultiSelect = false; BorderStyle = BorderStyle.None; OwnerDraw = true;
        HeaderStyle = ColumnHeaderStyle.Nonclickable;
        BackColor = UiTheme.Surface; ForeColor = UiTheme.Ink; ShowItemToolTips = true;
        AccessibleName = "下载列表";
        Columns.Add("文件名称", 280); Columns.Add("状态", 100); Columns.Add("下载进度", 180);
        Columns.Add("速度", 105); Columns.Add("大小", 105);
        var rows = new ImageList { ImageSize = new Size(1, 66), ColorDepth = ColorDepth.Depth32Bit };
        SmallImageList = rows;
        Disposed += (_, _) => rows.Dispose();
        DrawColumnHeader += (_, e) =>
        {
            using var brush = new SolidBrush(UiTheme.Background);
            e.Graphics.FillRectangle(brush, e.Bounds);
            TextRenderer.DrawText(e.Graphics, e.Header!.Text, Font, new Rectangle(e.Bounds.X + 16, e.Bounds.Y, e.Bounds.Width - 16, e.Bounds.Height),
                UiTheme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        };
        DrawItem += (_, _) => { };
        DrawSubItem += DrawCell;
    }

    private void DrawCell(object? sender, DrawListViewSubItemEventArgs e)
    {
        if (e.Item?.Tag is not DownloadItem item) return;
        int S(int value) => (int)(value * DeviceDpi / 96f);
        bool selected = e.Item.Selected;
        Color background = selected ? UiTheme.PrimarySoft : UiTheme.Surface;
        using var fill = new SolidBrush(background);
        e.Graphics.FillRectangle(fill, e.Bounds);
        using var line = new Pen(UiTheme.Border);
        e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        var bounds = new Rectangle(e.Bounds.X + S(16), e.Bounds.Y, Math.Max(0, e.Bounds.Width - S(24)), e.Bounds.Height);
        var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        Color statusColor = item.Status switch
        {
            DownloadStatus.Running or DownloadStatus.Completed => UiTheme.Primary,
            DownloadStatus.Failed => UiTheme.Error, DownloadStatus.Queued => UiTheme.Warning, _ => UiTheme.Muted
        };
        if (e.ColumnIndex == 0)
        {
            var title = new Rectangle(bounds.X, bounds.Y + S(10), bounds.Width, S(24));
            TextRenderer.DrawText(e.Graphics, item.Name, Font, title, UiTheme.Ink, flags);
            var sub = new Rectangle(bounds.X, bounds.Y + S(35), bounds.Width, S(20));
            string kind = item.Request.Source.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ? "MAGNET" :
                item.Request.Source.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) ? "TORRENT" :
                Uri.TryCreate(item.Request.Source, UriKind.Absolute, out var uri) ? uri.Scheme.ToUpperInvariant() : "文件";
            TextRenderer.DrawText(e.Graphics, $"{kind}  ·  {item.AddedAt:MM-dd HH:mm}", Font, sub, UiTheme.Muted, flags);
        }
        else if (e.ColumnIndex == 1) TextRenderer.DrawText(e.Graphics, item.StatusText, Font, bounds, statusColor, flags);
        else if (e.ColumnIndex == 2)
        {
            var text = new Rectangle(bounds.X, bounds.Y + S(10), bounds.Width, S(25));
            string label = item.Progress.Total > 0 || item.Status == DownloadStatus.Completed ? $"{item.Percent:0.0}%" :
                item.Status == DownloadStatus.Running ? "正在连接…" : "等待获取大小";
            TextRenderer.DrawText(e.Graphics, label, Font, text, UiTheme.Ink, flags);
            var track = new Rectangle(bounds.X + S(2), bounds.Y + S(43), Math.Max(0, bounds.Width - S(4)), S(5));
            using var trackBrush = new SolidBrush(UiTheme.Border);
            using var barBrush = new SolidBrush(item.Status == DownloadStatus.Failed ? UiTheme.Error : UiTheme.Primary);
            e.Graphics.FillRectangle(trackBrush, track);
            e.Graphics.FillRectangle(barBrush, new Rectangle(track.X, track.Y, (int)(track.Width * item.Percent / 100), track.Height));
        }
        else TextRenderer.DrawText(e.Graphics, e.SubItem?.Text, Font, bounds, e.ColumnIndex == 3 ? UiTheme.Primary : UiTheme.Muted, flags);
        if (selected && Focused && e.ColumnIndex == 0)
            ControlPaint.DrawFocusRectangle(e.Graphics, new Rectangle(e.Bounds.X + 1, e.Bounds.Y + 2, e.Bounds.Width - 2, e.Bounds.Height - 4), UiTheme.Ink, background);
    }
}
