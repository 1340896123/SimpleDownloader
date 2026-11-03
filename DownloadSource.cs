using System.Text;
using System.Text.RegularExpressions;

namespace SimpleDownloader;

internal sealed record DownloadSource(string Value, bool IsTorrent, bool IsMagnet, string FileName)
{
    public bool IsBt => IsTorrent || IsMagnet;
    public bool IsHttp => Value.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || Value.StartsWith("https:", StringComparison.OrdinalIgnoreCase);

    public static DownloadSource Parse(string input, string requestedName = "")
    {
        input = input.Trim();
        if (input.StartsWith("thunder://", StringComparison.OrdinalIgnoreCase))
        {
            string decoded;
            try { decoded = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(input[10..])); }
            catch (Exception ex) when (ex is FormatException or DecoderFallbackException) { throw new ArgumentException("迅雷专用链接编码无效。"); }
            if (!decoded.StartsWith("AA") || !decoded.EndsWith("ZZ")) throw new ArgumentException("迅雷专用链接格式无效。");
            input = decoded[2..^2];
        }
        if (File.Exists(input) && Path.GetExtension(input).Equals(".torrent", StringComparison.OrdinalIgnoreCase))
            return new(Path.GetFullPath(input), true, false, "");
        if (input.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        { TorrentManifest.MagnetHash(input); return new(input, false, true, ""); }
        string name = requestedName.Trim();
        {
            if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "ftp"))
                throw new ArgumentException("请输入 HTTP、HTTPS、FTP、magnet、thunder 链接，或选择种子文件。");
            if (name.Length == 0) name = Uri.UnescapeDataString(uri.Segments.LastOrDefault() ?? "").Trim('/');
            if (name.Length == 0) name = "download";
        }
        ValidateFileName(name);
        return new(input, false, false, name);
    }

    internal static void ValidateFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.EndsWith(' ') || name.EndsWith('.') || Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\.|$)", RegexOptions.IgnoreCase))
            throw new ArgumentException("文件名无效，请填写有效的 Windows 文件名。");
    }
}
