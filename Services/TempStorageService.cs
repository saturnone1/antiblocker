using System.Collections.Concurrent;

namespace antiblocker.Services;

public class TempStorageService : IDisposable
{
    private readonly string _storagePath;
    private readonly ConcurrentDictionary<string, TempFileInfo> _files = new();
    private readonly Timer _cleanupTimer;

    public TempStorageService()
    {
        _storagePath = Path.Combine(Path.GetTempPath(), "antiblocker_temp");
        Directory.CreateDirectory(_storagePath);

        // 30분마다 만료 파일 정리
        _cleanupTimer = new Timer(_ => CleanExpiredFiles(), null, TimeSpan.Zero, TimeSpan.FromMinutes(30));
    }

    public async Task<TempFileInfo> SaveFileAsync(Stream stream, string fileName, string contentType, long? contentLength)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        var safeName = Path.GetFileName(fileName);
        var filePath = Path.Combine(_storagePath, $"{id}_{safeName}");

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
        return info;
    }

    public TempFileInfo? GetFile(string id)
    {
        if (!_files.TryGetValue(id, out var info)) return null;
        if (DateTime.UtcNow > info.ExpiresAt)
        {
            RemoveFile(id);
            return null;
        }
        return info;
    }

    public List<TempFileInfo> GetAllFiles()
    {
        CleanExpiredFiles();
        return _files.Values.OrderByDescending(f => f.CreatedAt).ToList();
    }

    public void RemoveFile(string id)
    {
        if (_files.TryRemove(id, out var info))
        {
            try { File.Delete(info.FilePath); } catch { }
        }
    }

    private void CleanExpiredFiles()
    {
        foreach (var kvp in _files)
        {
            if (DateTime.UtcNow > kvp.Value.ExpiresAt)
                RemoveFile(kvp.Key);
        }
    }

    public void Dispose()
    {
        _cleanupTimer.Dispose();
        foreach (var kvp in _files)
        {
            try { File.Delete(kvp.Value.FilePath); } catch { }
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
