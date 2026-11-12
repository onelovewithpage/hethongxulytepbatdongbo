namespace FileProcessing.Shared.Services;

public class FileStorage
{
    public string RootPath { get; }
    public string UploadsDir { get; }
    public string ResultsDir { get; }

    public FileStorage(string rootPath)
    {
        RootPath = Path.GetFullPath(rootPath);
        UploadsDir = Path.Combine(RootPath, "uploads");
        ResultsDir = Path.Combine(RootPath, "results");

        Directory.CreateDirectory(UploadsDir);
        Directory.CreateDirectory(ResultsDir);
    }

    public async Task<(string StoredName, string RelativePath, long SizeBytes)> SaveUploadAsync(
        Stream content,
        string originalName,
        CancellationToken ct = default)
    {
        var ext = Path.GetExtension(originalName);
        var storedName = $"{Guid.NewGuid():N}{ext}";
        var fullPath = Path.Combine(UploadsDir, storedName);

        await using var fs = File.Create(fullPath);
        await content.CopyToAsync(fs, ct);

        var relPath = Path.Combine("uploads", storedName).Replace('\\', '/');
        return (storedName, relPath, fs.Length);
    }

    public string GetResultFullPath(string fileName)
    {
        var safeName = Path.GetFileName(fileName);
        return Path.Combine(ResultsDir, safeName);
    }

    public string ResolveFullPath(string relativePath)
    {
        var fullPath = Path.GetFullPath(Path.Combine(RootPath, relativePath));
        // Chan path traversal ra ngoai thu muc storage
        if (!fullPath.StartsWith(RootPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Duong dan tep khong hop le.");

        return fullPath;
    }

    public bool Exists(string relativePath)
    {
        return File.Exists(ResolveFullPath(relativePath));
    }

    public Stream OpenRead(string relativePath)
    {
        return File.OpenRead(ResolveFullPath(relativePath));
    }
}
