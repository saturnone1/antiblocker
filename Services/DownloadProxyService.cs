using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace antiblocker.Services;

public class DownloadProxyService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<DownloadProxyService> _logger;

    // SSRF 방어: 내부 IP 대역 및 메타데이터 서버 차단
    private static readonly string[] _blockedHosts =
    [
        "localhost", "127.", "0.0.0.0",
        "10.", "172.16.", "172.17.", "172.18.", "172.19.", "172.20.",
        "172.21.", "172.22.", "172.23.", "172.24.", "172.25.", "172.26.",
        "172.27.", "172.28.", "172.29.", "172.30.", "172.31.",
        "192.168.", "169.254.",   // link-local (AWS 메타데이터: 169.254.169.254)
        "::1", "fc00:", "fd"
    ];

    public DownloadProxyService(IHttpClientFactory httpClientFactory, ILogger<DownloadProxyService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<DownloadResult> GetDownloadInfoAsync(string url)
    {
        var client = _httpClientFactory.CreateClient("DownloadClient");
        var processedUrl = ProcessUrl(url);

        if (!IsUrlAllowed(processedUrl, out var blockReason))
            return new DownloadResult { Success = false, ErrorMessage = $"URL is not allowed: {blockReason}" };

        try
        {
            // HEAD 먼저 시도, 실패하면 GET (헤더만 읽기)로 fallback
            HttpResponseMessage response;
            try
            {
                var headRequest = new HttpRequestMessage(HttpMethod.Head, processedUrl);
                response = await client.SendAsync(headRequest).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
            }
            catch
            {
                // HEAD 실패 시 GET으로 재시도 (본문은 읽지 않음)
                response = await client.GetAsync(processedUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
            }

            var fileName = ExtractFileName(response.Content.Headers, response.RequestMessage?.RequestUri?.ToString() ?? processedUrl);
            var contentLength = response.Content.Headers.ContentLength;
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";

            response.Dispose();

            return new DownloadResult
            {
                Success = true,
                FileName = fileName,
                ContentLength = contentLength,
                ContentType = contentType
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GetDownloadInfoAsync failed for URL: {Url}", url);
            return new DownloadResult { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <summary>
    /// 원격 URL에서 파일 스트림을 다운로드합니다.
    /// </summary>
    /// <exception cref="HttpRequestException">HTTP 요청 실패 시</exception>
    /// <exception cref="TaskCanceledException">타임아웃 발생 시</exception>
    /// <exception cref="InvalidOperationException">SSRF 차단 URL 요청 시</exception>
    public async Task<(Stream Stream, string FileName, string ContentType, long? ContentLength)?> DownloadAsync(string url)
    {
        var processedUrl = ProcessUrl(url);

        if (!IsUrlAllowed(processedUrl, out var blockReason))
        {
            _logger.LogWarning("SSRF blocked URL: {Url}, reason: {Reason}", url, blockReason);
            throw new InvalidOperationException($"URL is not allowed: {blockReason}");
        }

        var client = _httpClientFactory.CreateClient("DownloadClient");

        try
        {
            var response = await client.GetAsync(processedUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            // 리다이렉트 후 최종 URL에서 파일명 추출
            var finalUrl = response.RequestMessage?.RequestUri?.ToString() ?? processedUrl;
            var fileName = ExtractFileName(response.Content.Headers, finalUrl);
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
            var contentLength = response.Content.Headers.ContentLength;
            var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);

            _logger.LogInformation("Download started: {FileName} ({ContentType}, {ContentLength} bytes) from {Url}",
                fileName, contentType, contentLength?.ToString() ?? "unknown", url);

            return (stream, fileName, contentType, contentLength);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "HTTP request failed while downloading URL: {Url}", url);
            throw;
        }
        catch (TaskCanceledException ex)
        {
            _logger.LogError(ex, "Download timed out for URL: {Url}", url);
            throw;
        }
    }

    /// <summary>
    /// SSRF 방어: localhost, 내부 IP, 클라우드 메타데이터 서버 URL을 차단합니다.
    /// </summary>
    private static bool IsUrlAllowed(string url, out string reason)
    {
        reason = "";

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            reason = "invalid URL format";
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            reason = $"scheme '{uri.Scheme}' is not allowed";
            return false;
        }

        var host = uri.Host.ToLowerInvariant();

        foreach (var blocked in _blockedHosts)
        {
            if (host == blocked.TrimEnd('.') || host.StartsWith(blocked, StringComparison.OrdinalIgnoreCase))
            {
                reason = $"host '{host}' is in blocked range";
                return false;
            }
        }

        return true;
    }

    private static string ProcessUrl(string url)
    {
        // Google Drive 공유 링크 변환
        if (url.Contains("drive.google.com/file/d/"))
        {
            var fileId = ExtractGoogleDriveFileId(url);
            if (fileId is not null)
                return $"https://drive.google.com/uc?export=download&id={fileId}";
        }

        return url;
    }

    private static string? ExtractGoogleDriveFileId(string url)
    {
        var parts = url.Split('/');
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] == "d" && i + 1 < parts.Length)
                return parts[i + 1].Split('?')[0]; // 쿼리스트링 제거
        }
        return null;
    }

    private static string ExtractFileName(HttpContentHeaders headers, string url)
    {
        // 1. Content-Disposition: filename* (RFC 5987, UTF-8 인코딩 우선)
        if (headers.ContentDisposition?.FileNameStar is { Length: > 0 } fileNameStar)
            return SanitizeFileName(fileNameStar);

        // 2. Content-Disposition: filename (따옴표/공백 처리)
        if (headers.ContentDisposition?.FileName is { Length: > 0 } fileNameRaw)
        {
            var cleaned = fileNameRaw.Trim().Trim('"');
            if (!string.IsNullOrEmpty(cleaned))
                return SanitizeFileName(cleaned);
        }

        // 3. Content-Disposition 헤더 원문 직접 파싱 (Google Drive 등 비표준 케이스)
        if (headers.TryGetValues("Content-Disposition", out var dispositionValues))
        {
            var raw = dispositionValues.FirstOrDefault() ?? "";

            // filename*=UTF-8''encoded_name 패턴
            var starMatch = Regex.Match(raw, @"filename\*\s*=\s*(?:UTF-8'')?(.+?)(?:;|$)", RegexOptions.IgnoreCase);
            if (starMatch.Success)
            {
                var decoded = Uri.UnescapeDataString(starMatch.Groups[1].Value.Trim().Trim('"'));
                if (!string.IsNullOrEmpty(decoded))
                    return SanitizeFileName(decoded);
            }

            // filename="name" 또는 filename=name 패턴
            var nameMatch = Regex.Match(raw, @"filename\s*=\s*""?([^"";]+)""?", RegexOptions.IgnoreCase);
            if (nameMatch.Success)
            {
                var name = nameMatch.Groups[1].Value.Trim();
                if (!string.IsNullOrEmpty(name))
                    return SanitizeFileName(name);
            }
        }

        // 4. URL 경로에서 파일명 추출 (리다이렉트 후 최종 URL 사용)
        try
        {
            var uri = new Uri(url);
            var path = uri.AbsolutePath;
            var segments = path.Split('/').Where(s => !string.IsNullOrEmpty(s)).ToArray();

            // 마지막 세그먼트에 확장자가 있으면 사용
            var lastSegment = segments.LastOrDefault();
            if (!string.IsNullOrEmpty(lastSegment) && lastSegment.Contains('.'))
                return SanitizeFileName(Uri.UnescapeDataString(lastSegment));

            // GitHub archive 패턴: /owner/repo/archive/refs/heads/branch.zip
            if (url.Contains("/archive/") && segments.Length >= 2)
            {
                var repoName = segments.Length >= 2 ? segments[1] : "download";
                var branch = segments.LastOrDefault() ?? "main";
                if (branch.Contains('.'))
                    return SanitizeFileName($"{repoName}-{branch}");
                return SanitizeFileName($"{repoName}-{branch}.zip");
            }
        }
        catch { }

        return "download";
    }

    /// <summary>
    /// Path Traversal 방어: 파일명에서 경로 구분자 및 위험 문자를 제거합니다.
    /// </summary>
    private static string SanitizeFileName(string fileName)
    {
        // 경로 구분자 및 위험 패턴 제거
        var name = Path.GetFileName(fileName);

        // null bytes, 제어 문자 제거
        name = Regex.Replace(name, @"[\x00-\x1f\x7f]", "");

        // 파일명이 비었거나 점으로만 구성된 경우 fallback
        if (string.IsNullOrWhiteSpace(name) || name.Trim('.').Length == 0)
            return "download";

        // 파일명 최대 길이 제한 (255자)
        if (name.Length > 255)
        {
            var ext = Path.GetExtension(name);
            name = Path.GetFileNameWithoutExtension(name)[..Math.Min(255 - ext.Length, 251)] + ext;
        }

        return name;
    }
}

public class DownloadResult
{
    public bool Success { get; set; }
    public string FileName { get; set; } = "";
    public long? ContentLength { get; set; }
    public string ContentType { get; set; } = "";
    public string? ErrorMessage { get; set; }
}
