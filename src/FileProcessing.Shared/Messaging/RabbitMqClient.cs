using System.Text;
using System.Text.Json;
using RabbitMQ.Client;

namespace FileProcessing.Shared.Messaging;

public class RabbitMqClient(RabbitMqSettings settings) : IAsyncDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private IConnection? _connection;

    public RabbitMqSettings Settings => settings;

    public async Task<IConnection> GetConnectionAsync(CancellationToken ct = default)
    {
        if (_connection is { IsOpen: true })
            return _connection;

        await _lock.WaitAsync(ct);
        try
        {
            if (_connection is { IsOpen: true })
                return _connection;

            var factory = new ConnectionFactory
            {
                HostName = settings.Host,
                Port = settings.Port,
                UserName = settings.UserName,
                Password = settings.Password
            };

            _connection = await factory.CreateConnectionAsync(ct);
            return _connection;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task EnsureTopologyAsync(IChannel ch, CancellationToken ct = default)
    {
        // Khai bao Dead-Letter Exchange va Queue de luu cac job loi sau khi het retry
        await ch.ExchangeDeclareAsync(settings.DeadLetterExchange, ExchangeType.Direct, durable: true, cancellationToken: ct);
        await ch.QueueDeclareAsync(settings.DeadLetterQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
        await ch.QueueBindAsync(settings.DeadLetterQueue, settings.DeadLetterExchange, settings.JobQueue, cancellationToken: ct);

        var args = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = settings.DeadLetterExchange,
            ["x-dead-letter-routing-key"] = settings.JobQueue
        };

        await ch.QueueDeclareAsync(settings.JobQueue, durable: true, exclusive: false, autoDelete: false, arguments: args, cancellationToken: ct);
        await ch.ExchangeDeclareAsync(settings.EventsExchange, ExchangeType.Topic, durable: true, cancellationToken: ct);
    }

    public async Task PublishJobAsync(JobQueueMessage msg, CancellationToken ct = default)
    {
        var conn = await GetConnectionAsync(ct);
        await using var ch = await conn.CreateChannelAsync(cancellationToken: ct);
        await EnsureTopologyAsync(ch, ct);

        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(msg));
        var props = new BasicProperties { Persistent = true };

        await ch.BasicPublishAsync(
            exchange: "",
            routingKey: settings.JobQueue,
            mandatory: false,
            basicProperties: props,
            body: body,
            cancellationToken: ct);
    }

    public async Task PublishEventAsync(JobEventMessage ev, CancellationToken ct = default)
    {
        var conn = await GetConnectionAsync(ct);
        await using var ch = await conn.CreateChannelAsync(cancellationToken: ct);
        await EnsureTopologyAsync(ch, ct);

        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(ev));
        var props = new BasicProperties { ContentType = "application/json" };

        await ch.BasicPublishAsync(
            exchange: settings.EventsExchange,
            routingKey: ev.EventType,
            mandatory: false,
            basicProperties: props,
            body: body,
            cancellationToken: ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
            await _connection.DisposeAsync();
        _lock.Dispose();
    }
}
