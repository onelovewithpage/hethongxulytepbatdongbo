using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FileProcessing.Shared.Data;
using FileProcessing.Shared.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace FileProcessing.Tests;

public class TestApiFactory : WebApplicationFactory<Program>
{
    public string TempStorage { get; } = Path.Combine(Path.GetTempPath(), $"fp_api_{Guid.NewGuid():N}");
    private readonly string _dbName = $"fp_db_{Guid.NewGuid():N}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, cfg) =>
        {
            cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RabbitMq:Enabled"] = "false",
                ["Storage:RootPath"] = TempStorage
            });
        });

        builder.ConfigureServices(services =>
        {
            var efServices = services
                .Where(d => d.ServiceType.FullName?.Contains("DbContextOptions") == true || d.ServiceType == typeof(AppDbContext))
                .ToList();
            foreach (var d in efServices)
                services.Remove(d);

            services.AddDbContext<AppDbContext>(opt => opt.UseInMemoryDatabase(_dbName));

            services.RemoveAll<FileStorage>();
            services.AddSingleton(new FileStorage(TempStorage));
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (Directory.Exists(TempStorage))
            Directory.Delete(TempStorage, true);
    }
}

public class ApiTests(TestApiFactory factory) : IClassFixture<TestApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Upload_CreateJob_CheckStatus_DownloadResult_And_GraphQL()
    {
        // 1. POST /files
        using var img = new Image<Rgba32>(320, 240, Color.DarkSlateBlue);
        using var ms = new MemoryStream();
        await img.SaveAsPngAsync(ms);

        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(ms.ToArray());
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "file", "demo.png");

        var uploadRes = await _client.PostAsync("/files", form);
        Assert.Equal(HttpStatusCode.Created, uploadRes.StatusCode);

        var uploadJson = await uploadRes.Content.ReadFromJsonAsync<JsonElement>();
        var fileId = uploadJson.GetProperty("id").GetGuid();

        // 2. POST /jobs
        var jobRes = await _client.PostAsJsonAsync("/jobs", new
        {
            fileId,
            operationType = "Thumbnail",
            executionMode = "AsyncQueue",
            parameters = new { width = 120, height = 120 }
        });
        Assert.Equal(HttpStatusCode.Accepted, jobRes.StatusCode);

        var jobJson = await jobRes.Content.ReadFromJsonAsync<JsonElement>();
        var jobId = jobJson.GetProperty("id").GetGuid();

        // 3. GET /jobs/{id} & GET /jobs
        var detailRes = await _client.GetAsync($"/jobs/{jobId}");
        Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);
        var detailJson = await detailRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Completed", detailJson.GetProperty("status").GetString());

        var listRes = await _client.GetAsync("/jobs");
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);

        // 4. GET /files/{id}/result
        var resultRes = await _client.GetAsync($"/files/{fileId}/result");
        Assert.Equal(HttpStatusCode.OK, resultRes.StatusCode);
        var resultBytes = await resultRes.Content.ReadAsByteArrayAsync();
        Assert.NotEmpty(resultBytes);

        // 5. POST /graphql
        var gqlRes = await _client.PostAsJsonAsync("/graphql", new
        {
            query = "{ jobStats { total completed } jobs { id status } }"
        });
        Assert.Equal(HttpStatusCode.OK, gqlRes.StatusCode);
        var gqlJson = await gqlRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(gqlJson.GetProperty("data").GetProperty("jobStats").GetProperty("completed").GetInt32() >= 1);
    }
}
