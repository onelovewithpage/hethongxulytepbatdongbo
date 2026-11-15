using FileProcessing.Shared.Data;
using FileProcessing.Shared.Models;
using FileProcessing.Shared.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FileProcessing.Api.Controllers;

[ApiController]
[Route("files")]
public class FilesController(AppDbContext db, FileStorage storage) : ControllerBase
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
            OriginalName = Path.GetFileName(file.FileName),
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
}
