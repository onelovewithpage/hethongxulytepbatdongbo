using System.Text;
using System.Text.Json;
using FileProcessing.Shared.Data;
using FileProcessing.Shared.Messaging;
using FileProcessing.Shared.Models;
using FileProcessing.Shared.Services;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace FileProcessing.Worker;

public class JobConsumerWorker(
    IServiceScopeFactory scopeFactory,
    RabbitMqClient mqClient,
    FileProcessor processor,
    ILogger<JobConsumerWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var conn = await mqClient.GetConnectionAsync(stoppingToken);
                await using var channel = await conn.CreateChannelAsync(cancellationToken: stoppingToken);
                await mqClient.EnsureTopologyAsync(channel, stoppingToken);

                // Moi worker chi nhan 1 job tai mot thoi diem de chia tai deu
                await channel.BasicQosAsync(0, 1, false, stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    await HandleMessageAsync(channel, ea, stoppingToken);
                };

                await channel.BasicConsumeAsync(
                    queue: mqClient.Settings.JobQueue,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                logger.LogInformation("Worker dang lang nghe hang doi {Queue}", mqClient.Settings.JobQueue);
                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Chua ket noi duoc RabbitMQ ({Msg}), thu lai sau 3 giay...", ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }

    private async Task HandleMessageAsync(IChannel channel, BasicDeliverEventArgs ea, CancellationToken ct)
    {
        var json = Encoding.UTF8.GetString(ea.Body.ToArray());
        var msg = JsonSerializer.Deserialize<JobQueueMessage>(json);
        if (msg is null)
        {
            await channel.BasicNackAsync(ea.DeliveryTag, false, false, ct);
            return;
        }

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var job = await db.Jobs.Include(j => j.File).FirstOrDefaultAsync(j => j.Id == msg.JobId, ct);
        if (job is null || job.File is null)
        {
            await channel.BasicAckAsync(ea.DeliveryTag, false, ct);
            return;
        }

        try
        {
            job.Status = JobStatus.Processing;
            job.Progress = 10;
            job.StartedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await TryPublishEventAsync(new JobEventMessage(job.Id, job.FileId, "job.started", "Processing", 10, "Worker", "Bat dau xu ly tep", null, DateTime.UtcNow), ct);

            var result = await processor.ProcessAsync(job.File, job.OperationType, job.ParametersJson, async (pct, text) =>
            {
                job.Progress = pct;
                await db.SaveChangesAsync(ct);
                await TryPublishEventAsync(new JobEventMessage(job.Id, job.FileId, "job.progress", "Processing", pct, "Worker", text, null, DateTime.UtcNow), ct);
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
            await TryPublishEventAsync(new JobEventMessage(job.Id, job.FileId, "job.completed", "Completed", 100, "Worker", $"Hoan thanh: {result.ResultName}", resultUrl, DateTime.UtcNow), ct);

            await channel.BasicAckAsync(ea.DeliveryTag, false, ct);
            logger.LogInformation("Hoan thanh job {JobId} -> {Result}", job.Id, result.ResultName);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Loi xu ly job {JobId} (lan thu {Attempt})", job.Id, msg.Attempt + 1);

            if (msg.Attempt + 1 < mqClient.Settings.MaxRetries)
            {
                job.RetryCount = msg.Attempt + 1;
                job.Status = JobStatus.Pending;
                await db.SaveChangesAsync(ct);

                await TryPublishEventAsync(new JobEventMessage(job.Id, job.FileId, "job.retry", "Pending", 0, "Worker", $"Thu lai lan {job.RetryCount}: {ex.Message}", null, DateTime.UtcNow), ct);
                await mqClient.PublishJobAsync(new JobQueueMessage(job.Id, msg.Attempt + 1), ct);
                await channel.BasicAckAsync(ea.DeliveryTag, false, ct);
            }
            else
            {
                job.Status = JobStatus.Failed;
                job.RetryCount = msg.Attempt + 1;
                job.ErrorMessage = ex.Message;
                job.CompletedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);

                await TryPublishEventAsync(new JobEventMessage(job.Id, job.FileId, "job.failed", "Failed", job.Progress, "Worker", ex.Message, null, DateTime.UtcNow), ct);

                // Khong requeue de RabbitMQ day sang Dead-Letter Queue
                await channel.BasicNackAsync(ea.DeliveryTag, false, requeue: false, ct);
            }
        }
    }

    private async Task TryPublishEventAsync(JobEventMessage ev, CancellationToken ct)
    {
        try
        {
            await mqClient.PublishEventAsync(ev, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Khong gui duoc event {Type}: {Msg}", ev.EventType, ex.Message);
        }
    }
}
