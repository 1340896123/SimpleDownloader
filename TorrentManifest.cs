using System.Security.Cryptography;
using BencodeNET.Objects;
using BencodeNET.Parsing;

namespace SimpleDownloader;

internal sealed record TorrentManifest(string InfoHash, string Name, ulong TotalSize, IReadOnlyList<string> Files)
{
    public static string MagnetHash(string magnet)
    {
        if (!Uri.TryCreate(magnet, UriKind.Absolute, out var uri) || uri.Scheme != "magnet")
            throw new ArgumentException("请输入有效的磁力链接。");
        foreach (string field in uri.Query.TrimStart('?').Split('&'))
        {
            string[] pair = field.Split('=', 2);
            if (pair.Length != 2 || pair[0] != "xt") continue;
            string value = Uri.UnescapeDataString(pair[1]);
            if (!value.StartsWith("urn:btih:", StringComparison.OrdinalIgnoreCase)) continue;
            string hash = value[9..];
            if (hash.Length == 40 && hash.All(Uri.IsHexDigit)) return hash.ToLowerInvariant();
            if (hash.Length == 32)
            {
                const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
                var bytes = new List<byte>();
                int bits = 0, buffer = 0;
                foreach (char character in hash.ToUpperInvariant())
                {
                    int digit = alphabet.IndexOf(character);
                    if (digit < 0) throw new ArgumentException("磁力链接的 BTIH 无效。");
                    buffer = (buffer << 5) | digit;
                    bits += 5;
                    if (bits >= 8) { bits -= 8; bytes.Add((byte)(buffer >> bits)); }
                }
                return Convert.ToHexString(bytes.ToArray()).ToLowerInvariant();
            }
        }
        throw new ArgumentException("迅雷 BT 模式需要包含有效 BTIH 的磁力链接。");
    }

    public static TorrentManifest Read(string path, string destination, string? expectedHash = null)
    {
        var file = new FileInfo(path);
        if (file.Length is <= 0 or > 16 * 1024 * 1024) throw new InvalidDataException("种子文件大小无效。");
        var root = new BencodeParser().Parse<BDictionary>(File.ReadAllBytes(path));
        if (!root.TryGetValue("info", out var value) || value is not BDictionary info)
            throw new InvalidDataException("种子缺少 info 字典。");
        string hash = Convert.ToHexString(SHA1.HashData(info.EncodeAsBytes())).ToLowerInvariant();
        if (expectedHash is not null && !hash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("种子校验失败，信息哈希与磁力链接不一致。");
        string name = Text(info, "name");
        ValidateSegment(name);
        if (info.TryGetValue("name.utf-8", out var utfName)) ValidateSegment(StringValue(utfName));
        ulong total = 0;
        var targets = new List<string>();
        if (info.TryGetValue("files", out var filesValue) && filesValue is BList files && files.Count > 0)
        {
            foreach (var item in files)
            {
                if (item is not BDictionary entry || !entry.TryGetValue("path", out var pathValue) || pathValue is not BList parts || parts.Count == 0)
                    throw new InvalidDataException("种子文件路径无效。");
                var segments = parts.Select(StringValue).ToArray();
                foreach (string segment in segments) ValidateSegment(segment);
                // The native SDK resolves file paths directly beneath its save directory.
                targets.Add(ValidateTarget(destination, segments));
                if (entry.TryGetValue("path.utf-8", out var utfPath) && utfPath is BList utfParts)
                {
                    foreach (var part in utfParts) ValidateSegment(StringValue(part));
                    targets.Add(ValidateTarget(destination, utfParts.Select(StringValue)));
                }
                total = checked(total + Length(entry));
            }
        }
        else
        {
            total = Length(info); targets.Add(ValidateTarget(destination, new[] { name }));
            if (info.TryGetValue("name.utf-8", out var utfTarget)) targets.Add(ValidateTarget(destination, new[] { StringValue(utfTarget) }));
        }
        return new(hash, name, total, targets);
    }

    private static string Text(BDictionary value, string key) =>
        value.TryGetValue(key, out var field) ? StringValue(field) : throw new InvalidDataException($"种子缺少 {key}。");

    private static string StringValue(IBObject value) => value is BString text ? text.ToString() ?? "" : throw new InvalidDataException("种子路径必须是字符串。");

    private static ulong Length(BDictionary entry) => entry.TryGetValue("length", out var value) && value is BNumber number && number.Value >= 0
        ? (ulong)number.Value : throw new InvalidDataException("种子文件长度无效。");

    private static void ValidateSegment(string segment)
    {
        string stem = segment.Split('.')[0].ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(segment) || segment is "." or ".." || segment.EndsWith(' ') || segment.EndsWith('.') ||
            segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || stem is "CON" or "PRN" or "AUX" or "NUL" ||
            (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && stem[3] is >= '0' and <= '9'))
            throw new InvalidDataException("种子包含 Windows 不支持的文件路径。");
    }

    private static string ValidateTarget(string destination, IEnumerable<string> segments)
    {
        string path = Path.GetFullPath(destination);
        // The SDK uses legacy MAX_PATH buffers. Reject rather than let it truncate a target.
        foreach (string segment in segments)
        {
            path = Path.Combine(path, segment);
            if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("保存路径包含链接，请选择普通目录。");
        }
        if (path.Length > 240) throw new InvalidDataException("保存路径过长，请选择较短的目录。");
        return path;
    }
}
