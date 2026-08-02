using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace antiblocker.Services;

public class TempStorageService : IDisposable
{
    private readonly string _storagePath;
    private readonly ConcurrentDictionary<string, TempFileInfo> _files = new();
    private readonly Timer _cleanupTimer;
    private readonly ILogger<TempStorageService> _logger;

    public TempStorageService(ILogger<TempStorageService> logger)
    {
        _logger = logger;
        _storagePath = Path.Combine(Path.GetTempPath(), "antiblocker_temp");
        Directory.CreateDirectory(_storagePath);

        // 30분마다 만료 파일 정리
        _cleanupTimer = new Timer(_ => CleanExpiredFiles(), null, TimeSpan.Zero, TimeSpan.FromMinutes(30));
    }

    public async Task<TempFileInfo> SaveFileAsync(Stream stream, string fileName, string contentType, long? contentLength)
    {
        var id = Guid.NewGuid().ToString("N")[..12];

        // Path Traversal 방어: Path.GetFileName으로 경로 구분자 제거 후 추가 sanitize
        var safeName = SanitizeFileName(fileName);
        var filePath = Path.Combine(_storagePath, $"{id}_{safeName}");

        // Combine 결과가 _storagePath 하위인지 재검증 (double-check)
        if (!filePath.StartsWith(_storagePath, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Path traversal attempt detected: fileName={FileName}", fileName);
            throw new InvalidOperationException("Invalid file name");
        }

        await using var fileStream = File.Create(filePath);
        await stream.CopyToAsync(fileStream);

        var info = new TempFileInfo
        {
            Id = id,
            FileName = safeName,
            ContentType = contentType,
            FileSize = fileStream.Length,
            FilePath = filePath,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddHours(1)
        };

        _files[id] = info;
        _logger.LogInformation("Temp file saved: {FileName} (id={Id}, size={Size} bytes)", safeName, id, fileStream.Length);
        return info;
    }

    public TempFileInfo? GetFile(string id)
    {
        if (!_files.TryGetValue(id, out var info)) return null;

        if (DateTime.UtcNow > info.ExpiresAt)
        {
            // 만료된 항목: 딕셔너리에서 제거 후 null 반환
            // RemoveFile은 TryRemove를 사용하므로 중복 호출 안전
            RemoveFile(id);
            return null;
        }

        return info;
    }

    public List<TempFileInfo> GetAllFiles()
    {
        CleanExpiredFiles();
        return [.. _files.Values.OrderByDescending(f => f.CreatedAt)];
    }

    public void RemoveFile(string id)
    {
        if (_files.TryRemove(id, out var info))
        {
            try
            {
                File.Delete(info.FilePath);
                _logger.LogDebug("Temp file deleted: {FileName} (id={Id})", info.FileName, id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete temp file: {FilePath}", info.FilePath);
            }
        }
    }

    private void CleanExpiredFiles()
    {
        var now = DateTime.UtcNow;
        foreach (var kvp in _files)
        {
            if (now > kvp.Value.ExpiresAt)
                RemoveFile(kvp.Key);
        }
    }

    /// <summary>
    /// Path Traversal 방어: 파일명에서 경로 구분자 및 위험 문자를 제거합니다.
    /// </summary>
    private static string SanitizeFileName(string fileName)
    {
        // 경로 구분자 제거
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

    public void Dispose()
    {
        _cleanupTimer.Dispose();
        foreach (var kvp in _files)
        {
            try { File.Delete(kvp.Value.FilePath); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete temp file on dispose: {FilePath}", kvp.Value.FilePath);
            }
        }
        GC.SuppressFinalize(this);
    }
}

public class TempFileInfo
{
    public string Id { get; set; } = "";
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long FileSize { get; set; }
    public string FilePath { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}
