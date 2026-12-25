using System.Text.Json.Serialization;
using FileProcessing.Api.GraphQL;
using FileProcessing.Api.Realtime;
using FileProcessing.Api.Services;
using FileProcessing.Shared.Data;
using FileProcessing.Shared.Grpc;
using FileProcessing.Shared.Messaging;
using FileProcessing.Shared.Services;
using Grpc.Net.Client;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connStr = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=localhost;Port=5432;Database=file_processing;Username=postgres;Password=postgres_password";

builder.Services.AddDbContext<AppDbContext>(opt => opt.UseNpgsql(connStr));

var storageRoot = builder.Configuration["Storage:RootPath"] ?? "../../storage";
builder.Services.AddSingleton(new FileStorage(storageRoot));
builder.Services.AddSingleton<FileProcessor>();
builder.Services.AddSingleton<JobNotifier>();

var grpcAddr = builder.Configuration["Grpc:WorkerAddress"] ?? "http://localhost:5001";
builder.Services.AddSingleton(_ => new FileProcessorRpc.FileProcessorRpcClient(GrpcChannel.ForAddress(grpcAddr)));

var mqSettings = builder.Configuration.GetSection("RabbitMq").Get<RabbitMqSettings>() ?? new RabbitMqSettings();
builder.Services.AddSingleton(mqSettings);
builder.Services.AddSingleton<RabbitMqClient>();
builder.Services.AddHostedService<EventListenerService>();

builder.Services.AddControllers()
    .AddJsonOptions(opt => opt.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services
    .AddGraphQLServer()
    .AddQueryType<JobQuery>()
    .AddMutationType<JobMutation>()
    .AddSubscriptionType<JobSubscription>()
    .AddInMemorySubscriptions();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddCors(opt => opt.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (db.Database.IsRelational())
        db.Database.EnsureCreated();
}

app.UseCors();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWebSockets();
app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.Map("/ws/jobs", async (HttpContext ctx, JobNotifier notifier, Guid? jobId) =>
{
    await notifier.HandleWebSocketAsync(ctx, jobId);
});
app.MapGet("/jobs/{id:guid}/stream", async (HttpContext ctx, JobNotifier notifier, Guid id) =>
{
    await notifier.HandleSseAsync(ctx, id);
});
app.MapGet("/events/stream", async (HttpContext ctx, JobNotifier notifier) =>
{
    await notifier.HandleSseAsync(ctx, null);
});
app.MapGraphQL();
app.MapControllers();

app.Run();

public partial class Program { }
