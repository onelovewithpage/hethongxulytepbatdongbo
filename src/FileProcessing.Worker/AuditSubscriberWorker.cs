using System.Text;
using System.Text.Json;
using FileProcessing.Shared.Data;
using FileProcessing.Shared.Messaging;
using FileProcessing.Shared.Models;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace FileProcessing.Worker;

public class AuditSubscriberWorker(
    IServiceScopeFactory scopeFactory,
    RabbitMqClient mqClient,
    ILogger<AuditSubscriberWorker> logger) : BackgroundService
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

                const string auditQueue = "worker.audit.events";
                await channel.QueueDeclareAsync(auditQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: stoppingToken);
                await channel.QueueBindAsync(auditQueue, mqClient.Settings.EventsExchange, "job.*", cancellationToken: stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    var json = Encoding.UTF8.GetString(ea.Body.ToArray());
                    var ev = JsonSerializer.Deserialize<JobEventMessage>(json);
                    if (ev is not null)
                    {
                        using var scope = scopeFactory.CreateScope();
                        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

                        db.JobEvents.Add(new JobEvent
                        {
                            JobId = ev.JobId,
                            EventType = ev.EventType,
                            Source = ev.Source,
                            Message = ev.Message,
                            Progress = ev.Progress,
                            CreatedAt = ev.Timestamp
                        });
                        await db.SaveChangesAsync(stoppingToken);
                    }

                    await channel.BasicAckAsync(ea.DeliveryTag, false, stoppingToken);
                };

                await channel.BasicConsumeAsync(auditQueue, autoAck: false, consumer: consumer, cancellationToken: stoppingToken);
                logger.LogInformation("AuditSubscriber dang ghi lich su event tu exchange {Ex}", mqClient.Settings.EventsExchange);

                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning("AuditSubscriber cho RabbitMQ ({Msg})...", ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }
}
