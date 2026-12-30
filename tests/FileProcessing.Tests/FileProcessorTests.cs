using System.IO.Compression;
using System.Text;
using FileProcessing.Shared.Models;
using FileProcessing.Shared.Services;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace FileProcessing.Tests;

public class FileProcessorTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"fp_test_{Guid.NewGuid():N}");
    private readonly FileStorage _storage;
    private readonly FileProcessor _processor;

    public FileProcessorTests()
    {
        _storage = new FileStorage(_tempRoot);
        _processor = new FileProcessor(_storage);
    }

    [Fact]
    public async Task Thumbnail_ResizesLargeImage()
    {
        var file = await CreateSampleImageAsync("sample.png", 600, 400);

        var result = await _processor.ProcessAsync(file, OperationType.Thumbnail, """{"width":150,"height":150}""");

        Assert.True(_storage.Exists(result.RelativePath));
        using var outImg = await Image.LoadAsync(_storage.ResolveFullPath(result.RelativePath));
        Assert.True(outImg.Width <= 150 && outImg.Height <= 150);
    }

    [Fact]
    public async Task ConvertFormat_ConvertsPngToWebp()
    {
        var file = await CreateSampleImageAsync("photo.png", 200, 200);

        var result = await _processor.ProcessAsync(file, OperationType.ConvertFormat, """{"format":"webp"}""");

        Assert.Equal("image/webp", result.ContentType);
        Assert.EndsWith(".webp", result.ResultName);
        Assert.True(result.SizeBytes > 0);
    }

    [Fact]
    public async Task Compress_CreatesValidZipArchive()
    {
        var data = Encoding.UTF8.GetBytes("Du lieu kiem thu nen ZIP");
        using var ms = new MemoryStream(data);
        var (stored, rel, size) = await _storage.SaveUploadAsync(ms, "note.txt");
        var file = new FileItem
        {
            OriginalName = "note.txt",
            StoredName = stored,
            ContentType = "text/plain",
            SizeBytes = size,
            StoragePath = rel
        };

        var result = await _processor.ProcessAsync(file, OperationType.Compress, """{"archive":"zip"}""");

        Assert.Equal("application/zip", result.ContentType);
        using var zip = ZipFile.OpenRead(_storage.ResolveFullPath(result.RelativePath));
        Assert.Single(zip.Entries);
        Assert.Equal("note.txt", zip.Entries[0].Name);
    }

    [Fact]
    public void FileStorage_BlocksPathTraversal()
    {
        Assert.Throws<InvalidOperationException>(() => _storage.ResolveFullPath("../../windows/system32"));
    }

    private async Task<FileItem> CreateSampleImageAsync(string name, int w, int h)
    {
        using var img = new Image<Rgba32>(w, h, Color.CornflowerBlue);
        using var ms = new MemoryStream();
        await img.SaveAsPngAsync(ms);
        ms.Position = 0;

        var (stored, rel, size) = await _storage.SaveUploadAsync(ms, name);
        return new FileItem
        {
            OriginalName = name,
            StoredName = stored,
            ContentType = "image/png",
            SizeBytes = size,
            StoragePath = rel
        };
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, true);
    }
}
