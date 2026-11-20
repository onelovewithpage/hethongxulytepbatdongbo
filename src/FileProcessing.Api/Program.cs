using System.Text.Json.Serialization;
using FileProcessing.Shared.Data;
using FileProcessing.Shared.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connStr = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=localhost;Port=5432;Database=file_processing;Username=postgres;Password=postgres_password";

builder.Services.AddDbContext<AppDbContext>(opt => opt.UseNpgsql(connStr));

var storageRoot = builder.Configuration["Storage:RootPath"] ?? "../../storage";
builder.Services.AddSingleton(new FileStorage(storageRoot));
builder.Services.AddSingleton<FileProcessor>();

builder.Services.AddControllers()
    .AddJsonOptions(opt => opt.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (db.Database.IsRelational())
        db.Database.EnsureCreated();
}

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapControllers();

app.Run();

public partial class Program { }
