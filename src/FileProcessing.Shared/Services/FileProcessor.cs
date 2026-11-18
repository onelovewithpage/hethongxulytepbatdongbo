using System.IO.Compression;
using System.Text.Json;
using FileProcessing.Shared.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Processing;

namespace FileProcessing.Shared.Services;

public record ProcessResult(
    string ResultName,
    string RelativePath,
    string ContentType,
    long SizeBytes);

public record FileInspectInfo(
    bool Exists,
    long SizeBytes,
    bool IsImage,
    int Width,
    int Height,
    string Format);

public class FileProcessor(FileStorage storage)
{
    public async Task<ProcessResult> ProcessAsync(
        FileItem file,
        OperationType operation,
        string parametersJson,
        Func<int, string, Task>? onProgress = null,
        CancellationToken ct = default)
    {
        var inputPath = storage.ResolveFullPath(file.StoragePath);
        if (!File.Exists(inputPath))
            throw new FileNotFoundException("Khong tim thay tep goc.", inputPath);

        var options = ParseParams(parametersJson);

        if (onProgress is not null)
            await onProgress(20, "Bat dau doc tep dau vao");

        return operation switch
        {
            OperationType.Thumbnail => await CreateThumbnailAsync(inputPath, file, options, onProgress, ct),
            OperationType.ConvertFormat => await ConvertImageAsync(inputPath, file, options, onProgress, ct),
            OperationType.Compress => await CompressFileAsync(inputPath, file, options, onProgress, ct),
            _ => throw new NotSupportedException($"Khong ho tro thao tac: {operation}")
        };
    }

    public async Task<FileInspectInfo> InspectAsync(string relativePath, CancellationToken ct = default)
    {
        var fullPath = storage.ResolveFullPath(relativePath);
        if (!File.Exists(fullPath))
            return new FileInspectInfo(false, 0, false, 0, 0, "unknown");

        var fi = new FileInfo(fullPath);
        try
        {
            var info = await Image.IdentifyAsync(fullPath, ct);
            if (info is not null)
            {
                return new FileInspectInfo(
                    true,
                    fi.Length,
                    true,
                    info.Width,
                    info.Height,
                    info.Metadata.DecodedImageFormat?.Name ?? "image");
            }
        }
        catch
        {
            // Khong phai tep anh, tra ve metadata co ban
        }

        return new FileInspectInfo(true, fi.Length, false, 0, 0, Path.GetExtension(fullPath).TrimStart('.'));
    }

    private async Task<ProcessResult> CreateThumbnailAsync(
        string inputPath,
        FileItem file,
        Dictionary<string, string> options,
        Func<int, string, Task>? onProgress,
        CancellationToken ct)
    {
        var width = GetInt(options, "width", 240);
        var height = GetInt(options, "height", 240);

        using var image = await Image.LoadAsync(inputPath, ct);

        if (onProgress is not null)
            await onProgress(55, $"Dang resize anh thanh {width}x{height}");

        image.Mutate(x => x.Resize(new ResizeOptions
        {
            Size = new Size(width, height),
            Mode = ResizeMode.Max
        }));

        var baseName = Path.GetFileNameWithoutExtension(file.OriginalName);
        var resultName = $"{baseName}_thumb_{Guid.NewGuid().ToString("N")[..6]}.png";
        var fullOut = storage.GetResultFullPath(resultName);

        await image.SaveAsync(fullOut, new PngEncoder(), ct);

        if (onProgress is not null)
            await onProgress(95, "Da luu thumbnail");

        var size = new FileInfo(fullOut).Length;
        return new ProcessResult(resultName, $"results/{resultName}", "image/png", size);
    }

    private async Task<ProcessResult> ConvertImageAsync(
        string inputPath,
        FileItem file,
        Dictionary<string, string> options,
        Func<int, string, Task>? onProgress,
        CancellationToken ct)
    {
        var format = options.TryGetValue("format", out var fmt) ? fmt.ToLowerInvariant() : "webp";

        using var image = await Image.LoadAsync(inputPath, ct);

        if (onProgress is not null)
            await onProgress(55, $"Dang chuyen doi sang dinh dang {format}");

        var baseName = Path.GetFileNameWithoutExtension(file.OriginalName);
        var ext = format == "jpeg" ? "jpg" : format;
        var resultName = $"{baseName}_{Guid.NewGuid().ToString("N")[..6]}.{ext}";
        var fullOut = storage.GetResultFullPath(resultName);

        string contentType;
        switch (format)
        {
            case "jpg":
            case "jpeg":
                await image.SaveAsync(fullOut, new JpegEncoder { Quality = 85 }, ct);
                contentType = "image/jpeg";
                break;
            case "png":
                await image.SaveAsync(fullOut, new PngEncoder(), ct);
                contentType = "image/png";
                break;
            case "bmp":
                await image.SaveAsync(fullOut, new BmpEncoder(), ct);
                contentType = "image/bmp";
                break;
            default:
                await image.SaveAsync(fullOut, new WebpEncoder { Quality = 85 }, ct);
                contentType = "image/webp";
                break;
        }

        if (onProgress is not null)
            await onProgress(95, "Da luu tep anh da chuyen doi");

        var size = new FileInfo(fullOut).Length;
        return new ProcessResult(resultName, $"results/{resultName}", contentType, size);
    }

    private async Task<ProcessResult> CompressFileAsync(
        string inputPath,
        FileItem file,
        Dictionary<string, string> options,
        Func<int, string, Task>? onProgress,
        CancellationToken ct)
    {
        var archive = options.TryGetValue("archive", out var arc) ? arc.ToLowerInvariant() : "zip";
        var baseName = Path.GetFileNameWithoutExtension(file.OriginalName);

        if (onProgress is not null)
            await onProgress(50, $"Dang nen tep bang {archive}");

        if (archive == "gzip" || archive == "gz")
        {
            var resultName = $"{file.OriginalName}_{Guid.NewGuid().ToString("N")[..6]}.gz";
            var fullOut = storage.GetResultFullPath(resultName);

            await using var src = File.OpenRead(inputPath);
            await using var dst = File.Create(fullOut);
            await using var gz = new GZipStream(dst, CompressionLevel.Optimal);
            await src.CopyToAsync(gz, ct);

            if (onProgress is not null)
                await onProgress(95, "Da nen GZIP xong");

            return new ProcessResult(resultName, $"results/{resultName}", "application/gzip", new FileInfo(fullOut).Length);
        }

        var zipName = $"{baseName}_{Guid.NewGuid().ToString("N")[..6]}.zip";
        var zipPath = storage.GetResultFullPath(zipName);

        await using (var fs = File.Create(zipPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry(file.OriginalName, CompressionLevel.Optimal);
            await using var entryStream = entry.Open();
            await using var src = File.OpenRead(inputPath);
            await src.CopyToAsync(entryStream, ct);
        }

        if (onProgress is not null)
            await onProgress(95, "Da nen ZIP xong");

        return new ProcessResult(zipName, $"results/{zipName}", "application/zip", new FileInfo(zipPath).Length);
    }

    private static Dictionary<string, string> ParseParams(string? json)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json))
            return dict;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return dict;

            foreach (var prop in doc.RootElement.EnumerateObject())
                dict[prop.Name] = prop.Value.ToString();
        }
        catch
        {
            // Bo qua JSON khong hop le, dung gia tri mac dinh
        }

        return dict;
    }

    private static int GetInt(Dictionary<string, string> map, string key, int fallback)
    {
        return map.TryGetValue(key, out var raw) && int.TryParse(raw, out var val) && val > 0
            ? Math.Min(val, 4096)
            : fallback;
    }
}
