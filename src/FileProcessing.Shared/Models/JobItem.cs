namespace FileProcessing.Shared.Models;

public enum JobStatus
{
    Pending,
    Processing,
    Completed,
    Failed
}

public enum OperationType
{
    Thumbnail,
    ConvertFormat,
    Compress
}

public enum ExecutionMode
{
    AsyncQueue,
    SyncRpc
}

public class JobItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FileId { get; set; }
    public FileItem? File { get; set; }

    public OperationType OperationType { get; set; }
    public ExecutionMode ExecutionMode { get; set; } = ExecutionMode.AsyncQueue;
    public string ParametersJson { get; set; } = "{}";

    public JobStatus Status { get; set; } = JobStatus.Pending;
    public int Progress { get; set; }
    public int RetryCount { get; set; }

    public string? ResultName { get; set; }
    public string? ResultContentType { get; set; }
    public long? ResultSizeBytes { get; set; }
    public string? ResultPath { get; set; }
    public string? ErrorMessage { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    public List<JobEvent> Events { get; set; } = [];
}
