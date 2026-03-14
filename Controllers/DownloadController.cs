using System.IO.Compression;
using Microsoft.AspNetCore.Mvc;
using antiblocker.Services;

namespace antiblocker.Controllers;

[ApiController]
[Route("api/[controller]")]
public class DownloadController : ControllerBase
{
    private readonly DownloadProxyService _downloadService;
    private readonly AuthService _authService;
    private readonly TempStorageService _tempStorage;
    private readonly ILogger<DownloadController> _logger;

    public DownloadController(
        DownloadProxyService downloadService,
        AuthService authService,
        TempStorageService tempStorage,
        ILogger<DownloadController> logger)
    {
        _downloadService = downloadService;
        _authService = authService;
        _tempStorage = tempStorage;
        _logger = logger;
    }

    // 1. 직접 다운로드 (프록시)
    [HttpGet("direct")]
    public async Task<IActionResult> Direct([FromQuery] string url, [FromQuery] string token)
    {
        if (!_authService.IsValidSession(token))
            return Unauthorized("Invalid or expired session");

        if (string.IsNullOrWhiteSpace(url))
            return BadRequest("URL is required");

        try
        {
            var result = await _downloadService.DownloadAsync(url);
            if (result is null)
                return BadRequest("Failed to download file");

            var (stream, fileName, contentType, contentLength) = result.Value;

            if (contentLength.HasValue)
                Response.Headers.Append("Content-Length", contentLength.Value.ToString());

            _logger.LogInformation("Direct download: {FileName} from {Url}", fileName, url);
            return File(stream, contentType, fileName);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning("Direct download blocked: {Url} — {Reason}", url, ex.Message);
            return BadRequest(ex.Message);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Direct download HTTP error: {Url}", url);
            return BadRequest($"Download failed: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            _logger.LogWarning("Direct download timed out: {Url}", url);
            return StatusCode(504, "Download timed out");
        }
    }

    // 2. Base64 인코딩 다운로드
    [HttpGet("base64")]
    public async Task<IActionResult> Base64Download([FromQuery] string url, [FromQuery] string token)
    {
        if (!_authService.IsValidSession(token))
            return Unauthorized("Invalid or expired session");

        if (string.IsNullOrWhiteSpace(url))
            return BadRequest("URL is required");

        try
        {
            var result = await _downloadService.DownloadAsync(url);
            if (result is null)
                return BadRequest("Failed to download file");

            var (stream, fileName, contentType, _) = result.Value;

            using var memStream = new MemoryStream();
            await stream.CopyToAsync(memStream);
            var base64 = Convert.ToBase64String(memStream.ToArray());

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("======================================");
            sb.AppendLine("AntiBlocker Base64 Encoded File");
            sb.AppendLine("======================================");
            sb.AppendLine($"Original File: {fileName}");
            sb.AppendLine($"Content-Type: {contentType}");
            sb.AppendLine($"Size: {memStream.Length:N0} bytes");
            sb.AppendLine("======================================");
            sb.AppendLine();
            sb.AppendLine("[How to decode]");
            sb.AppendLine("PowerShell:");
            sb.AppendLine("  $b64 = Get-Content \"this_file.txt\" | Where-Object { $_ -match '^[A-Za-z0-9+/=]' } | Out-String");
            sb.AppendLine($"  [System.IO.File]::WriteAllBytes(\"{fileName}\", [System.Convert]::FromBase64String($b64.Trim()))");
            sb.AppendLine();
            sb.AppendLine("Online:");
            sb.AppendLine("  https://base64.guru/converter/decode/file");
            sb.AppendLine();
            sb.AppendLine("======================================");
            sb.AppendLine("[BASE64 DATA START]");
            sb.AppendLine(base64);
            sb.AppendLine("[BASE64 DATA END]");
            var content = sb.ToString();

            var textBytes = System.Text.Encoding.UTF8.GetBytes(content);
            var outFileName = Path.GetFileNameWithoutExtension(fileName) + ".b64.txt";

            _logger.LogInformation("Base64 download: {FileName} ({Size} bytes) from {Url}", fileName, memStream.Length, url);
            return File(textBytes, "text/plain", outFileName);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning("Base64 download blocked: {Url} — {Reason}", url, ex.Message);
            return BadRequest(ex.Message);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Base64 download HTTP error: {Url}", url);
            return BadRequest($"Download failed: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            _logger.LogWarning("Base64 download timed out: {Url}", url);
            return StatusCode(504, "Download timed out");
        }
    }

    // 3. 파일 분할 다운로드
    [HttpGet("split")]
    public async Task<IActionResult> SplitDownload(
        [FromQuery] string url,
        [FromQuery] string token,
        [FromQuery] int chunkSizeMb = 5)
    {
        if (!_authService.IsValidSession(token))
            return Unauthorized("Invalid or expired session");

        if (string.IsNullOrWhiteSpace(url))
            return BadRequest("URL is required");

        try
        {
            var result = await _downloadService.DownloadAsync(url);
            if (result is null)
                return BadRequest("Failed to download file");

            var (stream, fileName, _, _) = result.Value;

            using var memStream = new MemoryStream();
            await stream.CopyToAsync(memStream);
            var allBytes = memStream.ToArray();

            var chunkSize = chunkSizeMb * 1024 * 1024;
            var totalChunks = (int)Math.Ceiling((double)allBytes.Length / chunkSize);

            // zipStream을 byte[]로 변환 후 반환: MemoryStream 누수 방지
            byte[] zipBytes;
            using (var zipStream = new MemoryStream())
            {
                using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var readmeEntry = archive.CreateEntry("README.txt");
                    await using (var writer = new StreamWriter(readmeEntry.Open()))
                    {
                        await writer.WriteLineAsync("======================================");
                        await writer.WriteLineAsync("AntiBlocker Split File");
                        await writer.WriteLineAsync("======================================");
                        await writer.WriteLineAsync($"Original File: {fileName}");
                        await writer.WriteLineAsync($"Total Size: {allBytes.Length:N0} bytes");
                        await writer.WriteLineAsync($"Chunks: {totalChunks} x {chunkSizeMb}MB");
                        await writer.WriteLineAsync("======================================");
                        await writer.WriteLineAsync();
                        await writer.WriteLineAsync("[How to merge]");
                        await writer.WriteLineAsync("PowerShell:");
                        await writer.WriteLineAsync($"  Get-Content .\\*.part -Encoding Byte -ReadCount 0 | Set-Content .\\{fileName} -Encoding Byte");
                        await writer.WriteLineAsync();
                        await writer.WriteLineAsync("CMD:");
                        await writer.WriteLineAsync($"  copy /b *.part {fileName}");
                        await writer.WriteLineAsync();
                        await writer.WriteLineAsync("Linux/Mac:");
                        await writer.WriteLineAsync($"  cat *.part > {fileName}");
                    }

                    for (int i = 0; i < totalChunks; i++)
                    {
                        var offset = i * chunkSize;
                        var length = Math.Min(chunkSize, allBytes.Length - offset);
                        var partName = $"{fileName}.part{(i + 1):D3}";

                        var entry = archive.CreateEntry(partName, CompressionLevel.NoCompression);
                        await using var entryStream = entry.Open();
                        await entryStream.WriteAsync(allBytes.AsMemory(offset, length));
                    }
                }

                zipBytes = zipStream.ToArray();
            }

            var zipFileName = Path.GetFileNameWithoutExtension(fileName) + "_split.zip";
            _logger.LogInformation("Split download: {FileName} → {Chunks} chunks from {Url}", fileName, totalChunks, url);
            return File(zipBytes, "application/zip", zipFileName);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning("Split download blocked: {Url} — {Reason}", url, ex.Message);
            return BadRequest(ex.Message);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Split download HTTP error: {Url}", url);
            return BadRequest($"Download failed: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            _logger.LogWarning("Split download timed out: {Url}", url);
            return StatusCode(504, "Download timed out");
        }
    }

    // 4. 확장자 변경 다운로드
    [HttpGet("rename")]
    public async Task<IActionResult> RenameDownload(
        [FromQuery] string url,
        [FromQuery] string token,
        [FromQuery] string ext = "txt")
    {
        if (!_authService.IsValidSession(token))
            return Unauthorized("Invalid or expired session");

        if (string.IsNullOrWhiteSpace(url))
            return BadRequest("URL is required");

        try
        {
            var result = await _downloadService.DownloadAsync(url);
            if (result is null)
                return BadRequest("Failed to download file");

            var (stream, fileName, contentType, contentLength) = result.Value;

            var originalExt = Path.GetExtension(fileName);
            var nameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
            var disguisedName = $"{nameWithoutExt}_was{originalExt.Replace(".", "")}.{ext.TrimStart('.')}";

            if (contentLength.HasValue)
                Response.Headers.Append("Content-Length", contentLength.Value.ToString());

            _logger.LogInformation("Rename download: {FileName} → {DisguisedName} from {Url}", fileName, disguisedName, url);
            return File(stream, "application/octet-stream", disguisedName);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning("Rename download blocked: {Url} — {Reason}", url, ex.Message);
            return BadRequest(ex.Message);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Rename download HTTP error: {Url}", url);
            return BadRequest($"Download failed: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            _logger.LogWarning("Rename download timed out: {Url}", url);
            return StatusCode(504, "Download timed out");
        }
    }

    // 5. 서버 임시 저장
    [HttpGet("save")]
    public async Task<IActionResult> SaveToServer([FromQuery] string url, [FromQuery] string token)
    {
        if (!_authService.IsValidSession(token))
            return Unauthorized("Invalid or expired session");

        if (string.IsNullOrWhiteSpace(url))
            return BadRequest("URL is required");

        try
        {
            var result = await _downloadService.DownloadAsync(url);
            if (result is null)
                return BadRequest("Failed to download file");

            var (stream, fileName, contentType, contentLength) = result.Value;
            var fileInfo = await _tempStorage.SaveFileAsync(stream, fileName, contentType, contentLength);

            _logger.LogInformation("Saved to server: {FileName} (id={Id}) from {Url}", fileInfo.FileName, fileInfo.Id, url);
            return Ok(new
            {
                fileInfo.Id,
                fileInfo.FileName,
                fileInfo.FileSize,
                fileInfo.ContentType,
                ExpiresAt = fileInfo.ExpiresAt.ToString("yyyy-MM-dd HH:mm:ss UTC"),
                DownloadUrl = $"/api/download/temp/{fileInfo.Id}"
            });
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning("Save to server blocked: {Url} — {Reason}", url, ex.Message);
            return BadRequest(ex.Message);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Save to server HTTP error: {Url}", url);
            return BadRequest($"Download failed: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            _logger.LogWarning("Save to server timed out: {Url}", url);
            return StatusCode(504, "Download timed out");
        }
    }

    // 임시 저장 파일 다운로드
    // File.OpenRead() → PhysicalFile()로 변경: ASP.NET Core가 파일 스트림 수명 관리
    [HttpGet("temp/{id}")]
    public IActionResult DownloadTemp(string id, [FromQuery] string token)
    {
        if (!_authService.IsValidSession(token))
            return Unauthorized("Invalid or expired session");

        var fileInfo = _tempStorage.GetFile(id);
        if (fileInfo is null)
            return NotFound("File not found or expired");

        _logger.LogInformation("Temp file download: {FileName} (id={Id})", fileInfo.FileName, id);
        return PhysicalFile(fileInfo.FilePath, fileInfo.ContentType, fileInfo.FileName);
    }

    // 임시 저장 파일 목록
    [HttpGet("temp")]
    public IActionResult ListTempFiles([FromQuery] string token)
    {
        if (!_authService.IsValidSession(token))
            return Unauthorized("Invalid or expired session");

        var files = _tempStorage.GetAllFiles().Select(f => new
        {
            f.Id,
            f.FileName,
            f.FileSize,
            f.ContentType,
            CreatedAt = f.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss UTC"),
            ExpiresAt = f.ExpiresAt.ToString("yyyy-MM-dd HH:mm:ss UTC")
        });

        return Ok(files);
    }

    // 임시 파일 삭제
    [HttpDelete("temp/{id}")]
    public IActionResult DeleteTemp(string id, [FromQuery] string token)
    {
        if (!_authService.IsValidSession(token))
            return Unauthorized("Invalid or expired session");

        _tempStorage.RemoveFile(id);
        _logger.LogInformation("Temp file deleted: id={Id}", id);
        return Ok("Deleted");
    }

    // 기존 엔드포인트 호환
    [HttpGet("legacy")]
    public Task<IActionResult> Download([FromQuery] string url, [FromQuery] string token)
        => Direct(url, token);
}
