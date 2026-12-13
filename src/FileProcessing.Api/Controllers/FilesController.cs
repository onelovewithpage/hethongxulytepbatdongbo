using FileProcessing.Shared.Data;
using FileProcessing.Shared.Grpc;
using FileProcessing.Shared.Models;
using FileProcessing.Shared.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FileProcessing.Api.Controllers;

public record RegisterFileRequest(string OriginalName, string StoragePath, string? ContentType);

[ApiController]
[Route("files")]
public class FilesController(
    AppDbContext db,
    FileStorage storage,
    FileProcessor processor,
    FileProcessorRpc.FileProcessorRpcClient grpcClient) : ControllerBase
{
    [HttpPost]
    [RequestSizeLimit(100_000_000)]
    public async Task<IActionResult> Upload(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "Chua chon tep hoac tep rong." });

        await using var stream = file.OpenReadStream();
        var (storedName, relPath, size) = await storage.SaveUploadAsync(stream, file.FileName, ct);

        var item = new FileItem
        {
            OriginalName = System.IO.Path.GetFileName(file.FileName),
            StoredName = storedName,
            ContentType = string.IsNullOrWhiteSpace(file.ContentType)
                ? "application/octet-stream"
                : file.ContentType,
            SizeBytes = size,
            StoragePath = relPath
        };

        db.Files.Add(item);
        await db.SaveChangesAsync(ct);

        return Created($"/files/{item.Id}", new
        {
            item.Id,
            item.OriginalName,
            item.ContentType,
            item.SizeBytes,
            item.StoragePath,
            item.CreatedAt
        });
    }

    [HttpPost("register")]
    public async Task<IActionResult> Register([FromBody] RegisterFileRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.OriginalName) || string.IsNullOrWhiteSpace(req.StoragePath))
            return BadRequest(new { error = "Thieu ten tep hoac duong dan luu tru." });

        if (!storage.Exists(req.StoragePath))
            return NotFound(new { error = "Khong tim thay tep tai duong dan da dang ky." });

        var info = new FileInfo(storage.ResolveFullPath(req.StoragePath));
        var item = new FileItem
        {
            OriginalName = System.IO.Path.GetFileName(req.OriginalName),
            StoredName = info.Name,
            ContentType = string.IsNullOrWhiteSpace(req.ContentType) ? "application/octet-stream" : req.ContentType,
            SizeBytes = info.Length,
            StoragePath = req.StoragePath.Replace('\\', '/')
        };

        db.Files.Add(item);
        await db.SaveChangesAsync(ct);

        return Created($"/files/{item.Id}", new
        {
            item.Id,
            item.OriginalName,
            item.ContentType,
            item.SizeBytes,
            item.StoragePath,
            item.CreatedAt
        });
    }

    [HttpGet]
    public async Task<IActionResult> GetAll(CancellationToken ct)
    {
        var files = await db.Files
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => new
            {
                x.Id,
                x.OriginalName,
                x.ContentType,
                x.SizeBytes,
                x.StoragePath,
                x.CreatedAt,
                JobCount = x.Jobs.Count
            })
            .ToListAsync(ct);

        return Ok(files);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var file = await db.Files
            .Include(x => x.Jobs)
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (file is null)
            return NotFound(new { error = "Khong tim thay tep." });

        return Ok(new
        {
            file.Id,
            file.OriginalName,
            file.ContentType,
            file.SizeBytes,
            file.StoragePath,
            file.CreatedAt,
            Jobs = file.Jobs.OrderByDescending(j => j.CreatedAt).Select(j => new
            {
                j.Id,
                j.OperationType,
                j.ExecutionMode,
                j.Status,
                j.Progress,
                j.ResultName,
                j.CreatedAt,
                j.CompletedAt
            })
        });
    }

    [HttpGet("{id:guid}/result")]
    public async Task<IActionResult> DownloadResult(Guid id, [FromQuery] Guid? jobId, CancellationToken ct)
    {
        var query = db.Jobs
            .Where(j => j.FileId == id && j.Status == JobStatus.Completed && j.ResultPath != null);

        if (jobId.HasValue)
            query = query.Where(j => j.Id == jobId.Value);

        var job = await query
            .OrderByDescending(j => j.CompletedAt)
            .FirstOrDefaultAsync(ct);

        if (job is null || string.IsNullOrEmpty(job.ResultPath))
            return NotFound(new { error = "Chua co ket qua xu ly cho tep nay." });

        if (!storage.Exists(job.ResultPath))
            return NotFound(new { error = "Tep ket qua khong ton tai tren o dia." });

        var stream = storage.OpenRead(job.ResultPath);
        return File(stream, job.ResultContentType ?? "application/octet-stream", job.ResultName ?? "result");
    }

    [HttpGet("{id:guid}/inspect")]
    public async Task<IActionResult> Inspect(Guid id, CancellationToken ct)
    {
        var file = await db.Files.FirstOrDefaultAsync(f => f.Id == id, ct);
        if (file is null)
            return NotFound(new { error = "Khong tim thay tep." });

        try
        {
            var reply = await grpcClient.InspectFileAsync(
                new InspectRequest { StoragePath = file.StoragePath },
                cancellationToken: ct);

            return Ok(new
            {
                source = "grpc",
                reply.Exists,
                reply.SizeBytes,
                reply.IsImage,
                reply.Width,
                reply.Height,
                reply.Format
            });
        }
        catch
        {
            var info = await processor.InspectAsync(file.StoragePath, ct);
            return Ok(new
            {
                source = "local-fallback",
                info.Exists,
                info.SizeBytes,
                info.IsImage,
                info.Width,
                info.Height,
                info.Format
            });
        }
    }
}
