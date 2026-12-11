using FileProcessing.Shared.Data;
using FileProcessing.Shared.Grpc;
using FileProcessing.Shared.Models;
using FileProcessing.Shared.Services;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;

namespace FileProcessing.Worker;

public class FileProcessorGrpcService(
    AppDbContext db,
    FileProcessor processor) : FileProcessorRpc.FileProcessorRpcBase
{
    public override async Task<InspectReply> InspectFile(InspectRequest request, ServerCallContext context)
    {
        var info = await processor.InspectAsync(request.StoragePath, context.CancellationToken);
        return new InspectReply
        {
            Exists = info.Exists,
            SizeBytes = info.SizeBytes,
            IsImage = info.IsImage,
            Width = info.Width,
            Height = info.Height,
            Format = info.Format
        };
    }

    public override async Task<ProcessReply> ProcessSync(ProcessRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.JobId, out var jobId))
            return new ProcessReply { Success = false, Status = "Failed", ErrorMessage = "JobId khong hop le." };

        var job = await db.Jobs.Include(j => j.File).FirstOrDefaultAsync(j => j.Id == jobId, context.CancellationToken);
        if (job is null || job.File is null)
            return new ProcessReply { Success = false, Status = "Failed", ErrorMessage = "Khong tim thay job hoac tep." };

        try
        {
            job.Status = JobStatus.Processing;
            job.Progress = 15;
            job.StartedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(context.CancellationToken);

            var result = await processor.ProcessAsync(job.File, job.OperationType, job.ParametersJson, null, context.CancellationToken);

            job.Status = JobStatus.Completed;
            job.Progress = 100;
            job.ResultName = result.ResultName;
            job.ResultPath = result.RelativePath;
            job.ResultContentType = result.ContentType;
            job.ResultSizeBytes = result.SizeBytes;
            job.CompletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(context.CancellationToken);

            return new ProcessReply
            {
                Success = true,
                Status = job.Status.ToString(),
                ResultName = result.ResultName,
                ResultPath = result.RelativePath
            };
        }
        catch (Exception ex)
        {
            job.Status = JobStatus.Failed;
            job.ErrorMessage = ex.Message;
            job.CompletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(context.CancellationToken);

            return new ProcessReply
            {
                Success = false,
                Status = job.Status.ToString(),
                ErrorMessage = ex.Message
            };
        }
    }

    public override async Task WatchProgress(
        ProcessRequest request,
        IServerStreamWriter<ProgressReply> responseStream,
        ServerCallContext context)
    {
        if (!Guid.TryParse(request.JobId, out var jobId))
            return;

        var job = await db.Jobs.Include(j => j.File).FirstOrDefaultAsync(j => j.Id == jobId, context.CancellationToken);
        if (job is null || job.File is null)
            return;

        await responseStream.WriteAsync(new ProgressReply
        {
            JobId = request.JobId,
            Status = "Processing",
            Progress = 10,
            Message = "Bat dau xu ly qua gRPC stream"
        });

        try
        {
            var result = await processor.ProcessAsync(job.File, job.OperationType, job.ParametersJson, async (pct, msg) =>
            {
                await responseStream.WriteAsync(new ProgressReply
                {
                    JobId = request.JobId,
                    Status = "Processing",
                    Progress = pct,
                    Message = msg
                });
            }, context.CancellationToken);

            job.Status = JobStatus.Completed;
            job.Progress = 100;
            job.ResultName = result.ResultName;
            job.ResultPath = result.RelativePath;
            job.ResultContentType = result.ContentType;
            job.ResultSizeBytes = result.SizeBytes;
            job.CompletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(context.CancellationToken);

            await responseStream.WriteAsync(new ProgressReply
            {
                JobId = request.JobId,
                Status = "Completed",
                Progress = 100,
                Message = "Hoan thanh"
            });
        }
        catch (Exception ex)
        {
            job.Status = JobStatus.Failed;
            job.ErrorMessage = ex.Message;
            job.CompletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(context.CancellationToken);

            await responseStream.WriteAsync(new ProgressReply
            {
                JobId = request.JobId,
                Status = "Failed",
                Progress = job.Progress,
                Message = ex.Message
            });
        }
    }
}
