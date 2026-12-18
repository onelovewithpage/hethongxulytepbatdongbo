using FileProcessing.Api.Realtime;
using FileProcessing.Shared.Data;
using FileProcessing.Shared.Messaging;
using FileProcessing.Shared.Models;
using FileProcessing.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace FileProcessing.Api.GraphQL;

public record JobStats(int Total, int Pending, int Processing, int Completed, int Failed);

public class JobQuery
{
    public async Task<List<FileItem>> GetFiles([Service] AppDbContext db, CancellationToken ct)
    {
        return await db.Files
            .OrderByDescending(f => f.CreatedAt)
            .Take(50)
            .ToListAsync(ct);
    }

    public async Task<List<JobItem>> GetJobs(
        [Service] AppDbContext db,
        JobStatus? status = null,
        OperationType? operationType = null,
        CancellationToken ct = default)
    {
        var query = db.Jobs.Include(j => j.File).AsQueryable();

        if (status.HasValue)
            query = query.Where(j => j.Status == status.Value);
        if (operationType.HasValue)
            query = query.Where(j => j.OperationType == operationType.Value);

        return await query
            .OrderByDescending(j => j.CreatedAt)
            .Take(100)
            .ToListAsync(ct);
    }

    public async Task<JobItem?> GetJobById([Service] AppDbContext db, Guid id, CancellationToken ct)
    {
        return await db.Jobs
            .Include(j => j.File)
            .Include(j => j.Events)
            .FirstOrDefaultAsync(j => j.Id == id, ct);
    }

    public async Task<JobStats> GetJobStats([Service] AppDbContext db, CancellationToken ct)
    {
        var grouped = await db.Jobs
            .GroupBy(j => j.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        int Count(JobStatus s) => grouped.FirstOrDefault(x => x.Status == s)?.Count ?? 0;

        return new JobStats(
            grouped.Sum(x => x.Count),
            Count(JobStatus.Pending),
            Count(JobStatus.Processing),
            Count(JobStatus.Completed),
            Count(JobStatus.Failed));
    }
}

public class JobMutation
{
    public async Task<JobItem> CreateJob(
        [Service] AppDbContext db,
        [Service] FileProcessor processor,
        [Service] JobNotifier notifier,
        [Service] RabbitMqClient mqClient,
        [Service] IConfiguration config,
        Guid fileId,
        OperationType operationType,
        ExecutionMode executionMode = ExecutionMode.AsyncQueue,
        string? parametersJson = "{}",
        CancellationToken ct = default)
    {
        var file = await db.Files.FirstOrDefaultAsync(f => f.Id == fileId, ct)
            ?? throw new GraphQLException("Khong tim thay tep nguon.");

        var job = new JobItem
        {
            FileId = file.Id,
            OperationType = operationType,
            ExecutionMode = executionMode,
            ParametersJson = string.IsNullOrWhiteSpace(parametersJson) ? "{}" : parametersJson,
            Status = JobStatus.Pending
        };

        db.Jobs.Add(job);
        await db.SaveChangesAsync(ct);

        notifier.Publish(new JobUpdateMessage(job.Id, job.FileId, "job.created", job.Status.ToString(), 0, "Tao job qua GraphQL", null, DateTime.UtcNow));

        if (executionMode == ExecutionMode.AsyncQueue && config.GetValue("RabbitMq:Enabled", true))
        {
            try
            {
                await mqClient.PublishJobAsync(new JobQueueMessage(job.Id), ct);
                return job;
            }
            catch
            {
                // Fallback xu ly cuc bo neu RabbitMQ chua chay
            }
        }

        try
        {
            job.Status = JobStatus.Processing;
            job.StartedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            var res = await processor.ProcessAsync(file, job.OperationType, job.ParametersJson, null, ct);

            job.Status = JobStatus.Completed;
            job.Progress = 100;
            job.ResultName = res.ResultName;
            job.ResultPath = res.RelativePath;
            job.ResultContentType = res.ContentType;
            job.ResultSizeBytes = res.SizeBytes;
            job.CompletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            notifier.Publish(new JobUpdateMessage(job.Id, job.FileId, "job.completed", "Completed", 100, "Hoan thanh", $"/files/{job.FileId}/result?jobId={job.Id}", DateTime.UtcNow));
        }
        catch (Exception ex)
        {
            job.Status = JobStatus.Failed;
            job.ErrorMessage = ex.Message;
            job.CompletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        return job;
    }

    public async Task<JobItem> RetryJob(
        [Service] AppDbContext db,
        [Service] RabbitMqClient mqClient,
        [Service] IConfiguration config,
        Guid id,
        CancellationToken ct = default)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == id, ct)
            ?? throw new GraphQLException("Khong tim thay job.");

        job.Status = JobStatus.Pending;
        job.Progress = 0;
        job.ErrorMessage = null;
        job.RetryCount += 1;
        await db.SaveChangesAsync(ct);

        if (config.GetValue("RabbitMq:Enabled", true))
            await mqClient.PublishJobAsync(new JobQueueMessage(job.Id, job.RetryCount), ct);

        return job;
    }
}

public class JobSubscription
{
    [Subscribe]
    [Topic(nameof(OnJobUpdated))]
    public JobUpdateMessage OnJobUpdated([EventMessage] JobUpdateMessage update) => update;
}
