using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SimpleDownloader;

internal sealed record AppRelease(Version Version, DateOnly Date, IReadOnlyList<string> Notes, Uri DownloadUrl, string Sha256, long SizeBytes);
internal sealed record UpdateResult(Version CurrentVersion, AppRelease Release)
{
    public bool IsNewer => Release.Version > CurrentVersion;
}

// Static HTTPS feeds and an explicit user download follow Velopack's separation
// of checking, downloading and applying an update; the existing NSIS installer remains in use.
internal sealed class UpdateClient
{
    internal static readonly Uri FeedUrl = new("https://sdown.123756.xyz/latest.json");
    internal static Version CurrentVersion
    {
        get
        {
            var version = typeof(UpdateClient).Assembly.GetName().Version!;
            return new(version.Major, version.Minor, Math.Max(0, version.Build));
        }
    }

    private const int MaximumFeedBytes = 64 * 1024;
    private static readonly HttpClient SharedHttp = new(new HttpClientHandler { AllowAutoRedirect = false })
    { Timeout = Timeout.InfiniteTimeSpan };
    private readonly HttpClient http;
    private readonly Version current;
    private readonly TimeSpan timeout;

    internal UpdateClient(HttpClient? http = null, Version? current = null, TimeSpan? timeout = null)
    { this.http = http ?? SharedHttp; this.current = current ?? CurrentVersion; this.timeout = timeout ?? TimeSpan.FromSeconds(20); }

    internal async Task<UpdateResult> CheckAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, FeedUrl);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.UserAgent.ParseAdd($"SimpleDownloader/{current}");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            // A redirect is not followed to a different server or an insecure origin.
            if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException("更新服务暂时不可用。");
            if (response.Content.Headers.ContentLength > MaximumFeedBytes) throw InvalidFeed();
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(buffer, deadline.Token).ConfigureAwait(false)) != 0)
            {
                if (bytes.Length + count > MaximumFeedBytes) throw InvalidFeed();
                bytes.Write(buffer, 0, count);
            }
            return new(current, Parse(bytes.ToArray()));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new TimeoutException("连接超时，请检查网络后重试。"); }
    }

    internal static AppRelease Parse(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length > MaximumFeedBytes) throw InvalidFeed();
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            string versionText = root.GetProperty("version").GetString() ?? "";
            if (!Regex.IsMatch(versionText, @"\A(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\z") ||
                !Version.TryParse(versionText, out var version)) throw InvalidFeed();
            string expectedDownload = $"https://sdown.123756.xyz/downloads/SimpleDownloader-Setup-{versionText}-win-x64.exe";
            if (root.GetProperty("downloadUrl").GetString() != expectedDownload) throw InvalidFeed();
            if (root.GetProperty("architecture").GetString() != "x64" || root.GetProperty("minimumWindowsVersion").GetString() != "10") throw InvalidFeed();
            if (!DateOnly.TryParseExact(root.GetProperty("releaseDate").GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) throw InvalidFeed();
            string hash = root.GetProperty("sha256").GetString() ?? "";
            if (!Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z")) throw InvalidFeed();
            long size = root.GetProperty("sizeBytes").GetInt64();
            if (size is <= 0 or > 5L * 1024 * 1024 * 1024) throw InvalidFeed();
            var notes = root.GetProperty("releaseNotes");
            if (notes.ValueKind != JsonValueKind.Array || notes.GetArrayLength() > 20) throw InvalidFeed();
            var lines = new List<string>();
            foreach (var note in notes.EnumerateArray())
            {
                var text = note.GetString();
                if (text is null || text.Length > 500 || text.Any(c => char.IsControl(c) && c is not '\n' and not '\r' and not '\t')) throw InvalidFeed();
                lines.Add(text);
            }
            return new(version, date, lines.AsReadOnly(), new(expectedDownload), hash.ToLowerInvariant(), size);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        { throw InvalidFeed(); }
    }

    private static InvalidDataException InvalidFeed() => new("更新信息暂时无法使用，请稍后重试。");
}
