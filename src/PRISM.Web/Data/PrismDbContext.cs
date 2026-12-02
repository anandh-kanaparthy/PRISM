using Microsoft.EntityFrameworkCore;
using PRISM.Web.Models;

namespace PRISM.Web.Data;

public class PrismDbContext : DbContext
{
    public PrismDbContext(DbContextOptions<PrismDbContext> options) : base(options)
    {
    }

    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentChunk> DocumentChunks => Set<DocumentChunk>();
    public DbSet<QueryHistory> QueryHistories => Set<QueryHistory>();
    public DbSet<QuerySource> QuerySources => Set<QuerySource>();
    public DbSet<SearchHistory> SearchHistories => Set<SearchHistory>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Document>(entity =>
        {
            entity.HasKey(d => d.Id);
            entity.Property(d => d.OriginalFileName).IsRequired().HasMaxLength(260);
            entity.Property(d => d.StoredFileName).IsRequired().HasMaxLength(120);
            entity.Property(d => d.FileExtension).IsRequired().HasMaxLength(16);
            entity.Property(d => d.ContentType).IsRequired().HasMaxLength(128);
            entity.Property(d => d.StoragePath).IsRequired().HasMaxLength(500);
            entity.Property(d => d.ProcessingMessage).HasMaxLength(1000);
            entity.HasIndex(d => d.UploadedAt);

            entity.HasMany(d => d.Chunks)
                .WithOne(c => c.Document)
                .HasForeignKey(c => c.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DocumentChunk>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Content).IsRequired();
            entity.HasIndex(c => new { c.DocumentId, c.ChunkIndex });
        });

        modelBuilder.Entity<QueryHistory>(entity =>
        {
            entity.HasKey(q => q.Id);
            entity.Property(q => q.Question).IsRequired().HasMaxLength(2000);
            entity.Property(q => q.Answer).IsRequired();
            entity.Property(q => q.ModelUsed).HasMaxLength(120);
            entity.HasIndex(q => q.CreatedAt);

            entity.HasMany(q => q.Sources)
                .WithOne(s => s.QueryHistory)
                .HasForeignKey(s => s.QueryHistoryId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<QuerySource>(entity =>
        {
            entity.HasKey(s => s.Id);
            entity.Property(s => s.DocumentNameSnapshot).IsRequired().HasMaxLength(260);
            entity.Property(s => s.ExcerptSnapshot).IsRequired().HasMaxLength(1000);
            entity.HasIndex(s => new { s.QueryHistoryId, s.Rank });

            entity.HasOne(s => s.DocumentChunk)
                .WithMany(c => c.QuerySources)
                .HasForeignKey(s => s.DocumentChunkId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<SearchHistory>(entity =>
        {
            entity.HasKey(s => s.Id);
            entity.Property(s => s.Query).IsRequired().HasMaxLength(300);
            entity.HasIndex(s => s.SearchedAt);
        });
    }
}
