using FileProcessing.Shared.Data;
using FileProcessing.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace FileProcessing.Api.GraphQL;

public class JobQuery
{
    public async Task<List<FileItem>> GetFiles([Service] AppDbContext db, CancellationToken ct)
    {
        return await db.Files
            .OrderByDescending(f => f.CreatedAt)
            .Take(50)
            .ToListAsync(ct);
    }

    public async Task<List<JobItem>> GetJobs(
        [Service] AppDbContext db,
        JobStatus? status = null,
        OperationType? operationType = null,
        CancellationToken ct = default)
    {
        var query = db.Jobs.Include(j => j.File).AsQueryable();

        if (status.HasValue)
            query = query.Where(j => j.Status == status.Value);
        if (operationType.HasValue)
            query = query.Where(j => j.OperationType == operationType.Value);

        return await query
            .OrderByDescending(j => j.CreatedAt)
            .Take(100)
            .ToListAsync(ct);
    }

    public async Task<JobItem?> GetJobById([Service] AppDbContext db, Guid id, CancellationToken ct)
    {
        return await db.Jobs
            .Include(j => j.File)
            .Include(j => j.Events)
            .FirstOrDefaultAsync(j => j.Id == id, ct);
    }
}
