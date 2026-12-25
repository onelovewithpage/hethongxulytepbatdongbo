using System.Text;
using System.Text.Json;
using FileProcessing.Api.GraphQL;
using FileProcessing.Api.Realtime;
using FileProcessing.Shared.Messaging;
using HotChocolate.Subscriptions;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace FileProcessing.Api.Services;

public class EventListenerService(
    RabbitMqClient mqClient,
    JobNotifier notifier,
    ITopicEventSender gqlSender,
    IConfiguration config,
    ILogger<EventListenerService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("RabbitMq:Enabled", true))
            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var conn = await mqClient.GetConnectionAsync(stoppingToken);
                await using var channel = await conn.CreateChannelAsync(cancellationToken: stoppingToken);
                await mqClient.EnsureTopologyAsync(channel, stoppingToken);

                const string queueName = "api.realtime.events";
                await channel.QueueDeclareAsync(queueName, durable: false, exclusive: false, autoDelete: true, cancellationToken: stoppingToken);
                await channel.QueueBindAsync(queueName, mqClient.Settings.EventsExchange, "job.*", cancellationToken: stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    var json = Encoding.UTF8.GetString(ea.Body.ToArray());
                    var ev = JsonSerializer.Deserialize<JobEventMessage>(json);
                    if (ev is not null)
                    {
                        var update = new JobUpdateMessage(
                            ev.JobId,
                            ev.FileId,
                            ev.EventType,
                            ev.Status,
                            ev.Progress,
                            ev.Message,
                            ev.ResultUrl,
                            ev.Timestamp);

                        notifier.Publish(update);
                        await gqlSender.SendAsync(nameof(JobSubscription.OnJobUpdated), update, stoppingToken);
                    }
                    await channel.BasicAckAsync(ea.DeliveryTag, false, stoppingToken);
                };

                await channel.BasicConsumeAsync(queueName, autoAck: false, consumer: consumer, cancellationToken: stoppingToken);
                logger.LogInformation("API dang nhan event Pub-Sub tu exchange {Ex}", mqClient.Settings.EventsExchange);

                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Chua ket noi duoc Pub-Sub ({Msg}), thu lai sau 3 giay...", ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }
}
