using System.Net.Http.Headers;

namespace antiblocker.Services;

public class DownloadProxyService
{
    private readonly IHttpClientFactory _httpClientFactory;

    public DownloadProxyService(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    public async Task<DownloadResult> GetDownloadInfoAsync(string url)
    {
        var client = _httpClientFactory.CreateClient("DownloadClient");
        var processedUrl = ProcessUrl(url);

        try
        {
            // HEAD 먼저 시도, 실패하면 GET (헤더만 읽기)로 fallback
            HttpResponseMessage response;
            try
            {
                var headRequest = new HttpRequestMessage(HttpMethod.Head, processedUrl);
                response = await client.SendAsync(headRequest);
                response.EnsureSuccessStatusCode();
            }
            catch
            {
                // HEAD 실패 시 GET으로 재시도 (본문은 읽지 않음)
                response = await client.GetAsync(processedUrl, HttpCompletionOption.ResponseHeadersRead);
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
            return new DownloadResult { Success = false, ErrorMessage = ex.Message };
        }
    }

    public async Task<(Stream Stream, string FileName, string ContentType, long? ContentLength)?> DownloadAsync(string url)
    {
        var client = _httpClientFactory.CreateClient("DownloadClient");
        var processedUrl = ProcessUrl(url);

        var response = await client.GetAsync(processedUrl, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();

        // 리다이렉트 후 최종 URL에서 파일명 추출
        var finalUrl = response.RequestMessage?.RequestUri?.ToString() ?? processedUrl;
        var fileName = ExtractFileName(response.Content.Headers, finalUrl);
        var contentType = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
        var contentLength = response.Content.Headers.ContentLength;
        var stream = await response.Content.ReadAsStreamAsync();

        return (stream, fileName, contentType, contentLength);
    }

    private static string ProcessUrl(string url)
    {
        // Google Drive 공유 링크 변환
        if (url.Contains("drive.google.com/file/d/"))
        {
            var fileId = ExtractGoogleDriveFileId(url);
            if (fileId != null)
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
                return parts[i + 1];
        }
        return null;
    }

    private static string ExtractFileName(HttpContentHeaders headers, string url)
    {
        // Content-Disposition 헤더에서 파일명 추출
        if (headers.ContentDisposition?.FileNameStar != null)
            return headers.ContentDisposition.FileNameStar;

        if (headers.ContentDisposition?.FileName != null)
            return headers.ContentDisposition.FileName.Trim('"');

        // URL에서 파일명 추출 (리다이렉트 후 최종 URL 사용)
        try
        {
            var uri = new Uri(url);
            var path = uri.AbsolutePath;
            var segments = path.Split('/').Where(s => !string.IsNullOrEmpty(s)).ToArray();

            // 마지막 세그먼트에 확장자가 있으면 사용
            var lastSegment = segments.LastOrDefault();
            if (!string.IsNullOrEmpty(lastSegment) && lastSegment.Contains('.'))
                return Uri.UnescapeDataString(lastSegment);

            // GitHub archive 패턴: /owner/repo/archive/refs/heads/branch.zip
            if (url.Contains("/archive/") && segments.Length >= 2)
            {
                var repoName = segments.Length >= 2 ? segments[1] : "download";
                var branch = segments.LastOrDefault() ?? "main";
                if (branch.Contains('.'))
                    return $"{repoName}-{branch}";
                return $"{repoName}-{branch}.zip";
            }
        }
        catch { }

        return "download";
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
