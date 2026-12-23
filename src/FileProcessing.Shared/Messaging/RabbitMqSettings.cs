namespace FileProcessing.Shared.Messaging;

public class RabbitMqSettings
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string UserName { get; set; } = "guest";
    public string Password { get; set; } = "guest";

    public string JobQueue { get; set; } = "file.jobs";
    public string DeadLetterExchange { get; set; } = "file.jobs.dlx";
    public string DeadLetterQueue { get; set; } = "file.jobs.dlq";
    public string EventsExchange { get; set; } = "file.events";
    public int MaxRetries { get; set; } = 3;
}

public record JobQueueMessage(Guid JobId, int Attempt = 0);

public record JobEventMessage(
    Guid JobId,
    Guid FileId,
    string EventType,
    string Status,
    int Progress,
    string Source,
    string Message,
    string? ResultUrl,
    DateTime Timestamp);
