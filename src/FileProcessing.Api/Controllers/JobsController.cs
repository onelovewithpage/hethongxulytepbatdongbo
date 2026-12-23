using System.Text.Json;
using FileProcessing.Api.Realtime;
using FileProcessing.Shared.Data;
using FileProcessing.Shared.Grpc;
using FileProcessing.Shared.Messaging;
using FileProcessing.Shared.Models;
using FileProcessing.Shared.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FileProcessing.Api.Controllers;

public record CreateJobRequest(
    Guid FileId,
    OperationType OperationType,
    ExecutionMode ExecutionMode = ExecutionMode.AsyncQueue,
    Dictionary<string, object>? Parameters = null);

[ApiController]
[Route("jobs")]
public class JobsController(
    AppDbContext db,
    FileStorage storage,
    FileProcessor processor,
    JobNotifier notifier,
    FileProcessorRpc.FileProcessorRpcClient grpcClient,
    RabbitMqClient mqClient,
    IConfiguration config) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateJobRequest req, CancellationToken ct)
    {
        var file = await db.Files.FirstOrDefaultAsync(f => f.Id == req.FileId, ct);
        if (file is null)
            return NotFound(new { error = "Khong tim thay tep nguon." });

        var job = new JobItem
        {
            FileId = file.Id,
            OperationType = req.OperationType,
            ExecutionMode = req.ExecutionMode,
            ParametersJson = req.Parameters is null ? "{}" : JsonSerializer.Serialize(req.Parameters),
            Status = JobStatus.Pending,
            Progress = 0
        };

        db.Jobs.Add(job);
        await db.SaveChangesAsync(ct);

        notifier.Publish(new JobUpdateMessage(job.Id, job.FileId, "job.created", job.Status.ToString(), 0, "Da tao job", null, DateTime.UtcNow));

        if (job.ExecutionMode == ExecutionMode.SyncRpc)
        {
            try
            {
                await grpcClient.ProcessSyncAsync(new ProcessRequest { JobId = job.Id.ToString() }, cancellationToken: ct);
                await db.Entry(job).ReloadAsync(ct);
                var url = job.Status == JobStatus.Completed ? $"/files/{job.FileId}/result?jobId={job.Id}" : null;
                notifier.Publish(new JobUpdateMessage(job.Id, job.FileId, job.Status == JobStatus.Completed ? "job.completed" : "job.failed", job.Status.ToString(), job.Progress, job.ErrorMessage ?? "Xu ly SyncRpc xong", url, DateTime.UtcNow));
                return Ok(ToDto(job, file.OriginalName));
            }
            catch
            {
                await ProcessLocallyAsync(job, file, ct);
                return Ok(ToDto(job, file.OriginalName));
            }
        }

        var mqEnabled = config.GetValue("RabbitMq:Enabled", true);
        if (mqEnabled)
        {
            try
            {
                await mqClient.PublishEventAsync(new JobEventMessage(job.Id, job.FileId, "job.created", "Pending", 0, "FileApi", "Da dua job vao hang doi RabbitMQ", null, DateTime.UtcNow), ct);
                await mqClient.PublishJobAsync(new JobQueueMessage(job.Id), ct);
                return Accepted($"/jobs/{job.Id}", ToDto(job, file.OriginalName));
            }
            catch
            {
                // Fallback xu ly cuc bo neu RabbitMQ chua khoi dong
            }
        }

        await ProcessLocallyAsync(job, file, ct);
        return Accepted($"/jobs/{job.Id}", ToDto(job, file.OriginalName));
    }

    private async Task ProcessLocallyAsync(JobItem job, FileItem file, CancellationToken ct)
    {
        try
        {
            job.Status = JobStatus.Processing;
            job.StartedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            notifier.Publish(new JobUpdateMessage(job.Id, job.FileId, "job.started", job.Status.ToString(), 10, "Dang xu ly tep", null, DateTime.UtcNow));

            var result = await processor.ProcessAsync(file, job.OperationType, job.ParametersJson, (pct, msg) =>
            {
                notifier.Publish(new JobUpdateMessage(job.Id, job.FileId, "job.progress", "Processing", pct, msg, null, DateTime.UtcNow));
                return Task.CompletedTask;
            }, ct);

            job.Status = JobStatus.Completed;
            job.Progress = 100;
            job.ResultName = result.ResultName;
            job.ResultPath = result.RelativePath;
            job.ResultContentType = result.ContentType;
            job.ResultSizeBytes = result.SizeBytes;
            job.CompletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            var resultUrl = $"/files/{job.FileId}/result?jobId={job.Id}";
            notifier.Publish(new JobUpdateMessage(job.Id, job.FileId, "job.completed", job.Status.ToString(), 100, "Xu ly thanh cong", resultUrl, DateTime.UtcNow));
        }
        catch (Exception ex)
        {
            job.Status = JobStatus.Failed;
            job.ErrorMessage = ex.Message;
            job.CompletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            notifier.Publish(new JobUpdateMessage(job.Id, job.FileId, "job.failed", job.Status.ToString(), job.Progress, ex.Message, null, DateTime.UtcNow));
        }
    }

    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] JobStatus? status,
        [FromQuery] OperationType? operationType,
        [FromQuery] Guid? fileId,
        CancellationToken ct)
    {
        var query = db.Jobs.Include(j => j.File).AsQueryable();

        if (status.HasValue)
            query = query.Where(j => j.Status == status.Value);
        if (operationType.HasValue)
            query = query.Where(j => j.OperationType == operationType.Value);
        if (fileId.HasValue)
            query = query.Where(j => j.FileId == fileId.Value);

        var items = await query
            .OrderByDescending(j => j.CreatedAt)
            .Take(100)
            .ToListAsync(ct);

        return Ok(items.Select(j => ToDto(j, j.File?.OriginalName)));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var job = await db.Jobs
            .Include(j => j.File)
            .Include(j => j.Events)
            .FirstOrDefaultAsync(j => j.Id == id, ct);

        if (job is null)
            return NotFound(new { error = "Khong tim thay job." });

        return Ok(new
        {
            job.Id,
            job.FileId,
            FileName = job.File?.OriginalName,
            job.OperationType,
            job.ExecutionMode,
            job.ParametersJson,
            job.Status,
            job.Progress,
            job.RetryCount,
            job.ResultName,
            job.ResultContentType,
            job.ResultSizeBytes,
            job.ResultPath,
            ResultUrl = job.Status == JobStatus.Completed ? $"/files/{job.FileId}/result?jobId={job.Id}" : null,
            job.ErrorMessage,
            job.CreatedAt,
            job.StartedAt,
            job.CompletedAt,
            Events = job.Events.OrderBy(e => e.CreatedAt).Select(e => new
            {
                e.Id,
                e.EventType,
                e.Source,
                e.Message,
                e.Progress,
                e.CreatedAt
            })
        });
    }

    [HttpGet("{id:guid}/result")]
    public async Task<IActionResult> DownloadJobResult(Guid id, CancellationToken ct)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || job.Status != JobStatus.Completed || string.IsNullOrEmpty(job.ResultPath))
            return NotFound(new { error = "Job chua hoan thanh hoac khong co ket qua." });

        if (!storage.Exists(job.ResultPath))
            return NotFound(new { error = "Tep ket qua khong ton tai." });

        return File(storage.OpenRead(job.ResultPath), job.ResultContentType ?? "application/octet-stream", job.ResultName ?? "result");
    }

    [HttpGet("{id:guid}/events")]
    public async Task<IActionResult> GetEvents(Guid id, CancellationToken ct)
    {
        var events = await db.JobEvents
            .Where(e => e.JobId == id)
            .OrderBy(e => e.CreatedAt)
            .ToListAsync(ct);

        return Ok(events);
    }

    private static object ToDto(JobItem j, string? fileName) => new
    {
        j.Id,
        j.FileId,
        FileName = fileName,
        j.OperationType,
        j.ExecutionMode,
        j.Status,
        j.Progress,
        j.RetryCount,
        j.ResultName,
        j.ResultSizeBytes,
        ResultUrl = j.Status == JobStatus.Completed ? $"/files/{j.FileId}/result?jobId={j.Id}" : null,
        j.ErrorMessage,
        j.CreatedAt,
        j.CompletedAt
    };
}
