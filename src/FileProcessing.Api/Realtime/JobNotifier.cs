using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace FileProcessing.Api.Realtime;

public record JobUpdateMessage(
    Guid JobId,
    Guid FileId,
    string EventType,
    string Status,
    int Progress,
    string Message,
    string? ResultUrl,
    DateTime Timestamp);

public class JobNotifier
{
    private readonly ConcurrentDictionary<Guid, Channel<JobUpdateMessage>> _clients = new();

    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public (Guid Id, ChannelReader<JobUpdateMessage> Reader) Subscribe()
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateUnbounded<JobUpdateMessage>();
        _clients[id] = channel;
        return (id, channel.Reader);
    }

    public void Unsubscribe(Guid id)
    {
        if (_clients.TryRemove(id, out var ch))
            ch.Writer.TryComplete();
    }

    public void Publish(JobUpdateMessage update)
    {
        foreach (var ch in _clients.Values)
            ch.Writer.TryWrite(update);
    }

    public async Task HandleWebSocketAsync(HttpContext ctx, Guid? filterJobId)
    {
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
        var (subId, reader) = Subscribe();
        var ct = ctx.RequestAborted;

        // Doc tin nhan tu client de phat hien dong ket noi
        var receiveTask = Task.Run(async () =>
        {
            var buf = new byte[1024];
            try
            {
                while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    var res = await socket.ReceiveAsync(buf, ct);
                    if (res.MessageType == WebSocketMessageType.Close)
                        break;
                }
            }
            catch { }
        }, ct);

        try
        {
            await foreach (var msg in reader.ReadAllAsync(ct))
            {
                if (filterJobId.HasValue && msg.JobId != filterJobId.Value)
                    continue;

                if (socket.State != WebSocketState.Open)
                    break;

                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(msg, JsonOpt));
                await socket.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            Unsubscribe(subId);
            if (socket.State == WebSocketState.Open)
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closed", CancellationToken.None);
            await receiveTask;
        }
    }

    public async Task HandleSseAsync(HttpContext ctx, Guid? filterJobId)
    {
        ctx.Response.Headers.ContentType = "text/event-stream";
        ctx.Response.Headers.CacheControl = "no-cache";
        ctx.Response.Headers.Connection = "keep-alive";

        var (subId, reader) = Subscribe();
        var ct = ctx.RequestAborted;

        try
        {
            await ctx.Response.WriteAsync(": connected\n\n", ct);
            await ctx.Response.Body.FlushAsync(ct);

            await foreach (var msg in reader.ReadAllAsync(ct))
            {
                if (filterJobId.HasValue && msg.JobId != filterJobId.Value)
                    continue;

                var json = JsonSerializer.Serialize(msg, JsonOpt);
                await ctx.Response.WriteAsync($"event: {msg.EventType}\ndata: {json}\n\n", ct);
                await ctx.Response.Body.FlushAsync(ct);

                if (filterJobId.HasValue && (msg.Status == "Completed" || msg.Status == "Failed"))
                    break;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            Unsubscribe(subId);
        }
    }
}
