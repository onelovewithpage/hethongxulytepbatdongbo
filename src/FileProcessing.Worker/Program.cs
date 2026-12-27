using FileProcessing.Shared.Data;
using FileProcessing.Shared.Messaging;
using FileProcessing.Shared.Services;
using FileProcessing.Worker;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Mo cong HTTP/2 khong TLS cho giao tiep gRPC noi bo giua API va Worker
var grpcPort = builder.Configuration.GetValue("Grpc:Port", 5001);
builder.WebHost.ConfigureKestrel(opt =>
{
    opt.ListenAnyIP(grpcPort, o => o.Protocols = HttpProtocols.Http2);
});

var connStr = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=localhost;Port=5432;Database=file_processing;Username=postgres;Password=postgres_password";

builder.Services.AddDbContext<AppDbContext>(opt => opt.UseNpgsql(connStr));

var storageRoot = builder.Configuration["Storage:RootPath"] ?? "../../storage";
builder.Services.AddSingleton(new FileStorage(storageRoot));
builder.Services.AddSingleton<FileProcessor>();

var mqSettings = builder.Configuration.GetSection("RabbitMq").Get<RabbitMqSettings>() ?? new RabbitMqSettings();
builder.Services.AddSingleton(mqSettings);
builder.Services.AddSingleton<RabbitMqClient>();
builder.Services.AddHostedService<JobConsumerWorker>();
builder.Services.AddHostedService<AuditSubscriberWorker>();

builder.Services.AddGrpc();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (db.Database.IsRelational())
        db.Database.EnsureCreated();
}

app.MapGrpcService<FileProcessorGrpcService>();

app.Run();
