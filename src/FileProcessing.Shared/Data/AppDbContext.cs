using FileProcessing.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace FileProcessing.Shared.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<FileItem> Files => Set<FileItem>();
    public DbSet<JobItem> Jobs => Set<JobItem>();
    public DbSet<JobEvent> JobEvents => Set<JobEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FileItem>(e =>
        {
            e.ToTable("files");
            e.HasKey(x => x.Id);
            e.Property(x => x.OriginalName).HasMaxLength(255).IsRequired();
            e.Property(x => x.StoredName).HasMaxLength(255).IsRequired();
            e.Property(x => x.ContentType).HasMaxLength(120).IsRequired();
            e.Property(x => x.StoragePath).HasMaxLength(500).IsRequired();
        });

        modelBuilder.Entity<JobItem>(e =>
        {
            e.ToTable("jobs");
            e.HasKey(x => x.Id);
            e.Property(x => x.OperationType).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.ExecutionMode).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.ParametersJson).HasMaxLength(2000);
            e.Property(x => x.ResultName).HasMaxLength(255);
            e.Property(x => x.ResultContentType).HasMaxLength(120);
            e.Property(x => x.ResultPath).HasMaxLength(500);

            e.HasOne(x => x.File)
                .WithMany(f => f.Jobs)
                .HasForeignKey(x => x.FileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<JobEvent>(e =>
        {
            e.ToTable("job_events");
            e.HasKey(x => x.Id);
            e.Property(x => x.EventType).HasMaxLength(64).IsRequired();
            e.Property(x => x.Source).HasMaxLength(64).IsRequired();
            e.Property(x => x.Message).HasMaxLength(1000);

            e.HasOne(x => x.Job)
                .WithMany(j => j.Events)
                .HasForeignKey(x => x.JobId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
