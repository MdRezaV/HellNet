using Hell.Backend.Models;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Database;

public class HellDbContext : DbContext
{
    public HellDbContext(DbContextOptions<HellDbContext> options) : base(options)
    {
    }

    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<ChatContext> ChatContexts => Set<ChatContext>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<MessageVariant> MessageVariants => Set<MessageVariant>();
    public DbSet<ContentBlock> ContentBlocks => Set<ContentBlock>();
    public DbSet<ContextFileState> ContextFileStates => Set<ContextFileState>();
    public DbSet<ContextExpandedDir> ContextExpandedDirs => Set<ContextExpandedDir>();
    public DbSet<MessageFile> MessageFiles => Set<MessageFile>();
    public DbSet<ContextFeatureState> ContextFeatureStates => Set<ContextFeatureState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Workspace>(entity =>
        {
            entity.HasIndex(e => e.Path).IsUnique();
            entity.HasIndex(e => e.LastOpened);
            entity.HasMany(e => e.FileStates)
                .WithOne(e => e.Workspace)
                .HasForeignKey(e => e.WorkspaceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.ExpandedDirs)
                .WithOne(e => e.Workspace)
                .HasForeignKey(e => e.WorkspaceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.Contexts)
                .WithOne(e => e.Workspace)
                .HasForeignKey(e => e.WorkspaceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.FeatureStates)
                .WithOne(e => e.Workspace)
                .HasForeignKey(e => e.WorkspaceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ChatContext>(entity =>
        {
            entity.HasIndex(e => new { e.WorkspaceId, e.UpdatedAt });
            entity.HasIndex(e => e.UpdatedAt);
            entity.HasMany(e => e.Messages)
                .WithOne(e => e.Context)
                .HasForeignKey(e => e.ContextId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.ParentContext)
                .WithMany(e => e.SubTasks)
                .HasForeignKey(e => e.ParentContextId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Message>(entity =>
        {
            entity.HasIndex(e => new { e.ContextId, e.ParentVariantId });
            entity.HasOne(e => e.ParentVariant)
                .WithMany(e => e.Children)
                .HasForeignKey(e => e.ParentVariantId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(e => e.Variants)
                .WithOne(e => e.Message)
                .HasForeignKey(e => e.MessageId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MessageVariant>(entity =>
        {
            entity.HasIndex(e => new { e.MessageId, e.VariantIndex });
            entity.HasIndex(e => new { e.MessageId, e.IsActive });
            entity.HasMany(e => e.ContentBlocks)
                .WithOne(e => e.MessageVariant)
                .HasForeignKey(e => e.MessageVariantId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.Files)
                .WithOne(e => e.MessageVariant)
                .HasForeignKey(e => e.MessageVariantId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.Children)
                .WithOne(e => e.ParentVariant)
                .HasForeignKey(e => e.ParentVariantId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ContentBlock>(entity =>
        {
            entity.HasIndex(e => new { e.MessageVariantId, e.OrderIndex });
            entity.HasIndex(e => e.BlockType);
            entity.Property(e => e.IsApplied).HasDefaultValue(false);
            entity.Property(e => e.IsExecuted).HasDefaultValue(false);
        });

        modelBuilder.Entity<MessageFile>(entity =>
        {
            entity.HasIndex(e => e.MessageVariantId);
            entity.HasIndex(e => new { e.MessageVariantId, e.RelativePath }).IsUnique();
        });

        modelBuilder.Entity<ContextFileState>(entity =>
        {
            entity.HasKey(e => new { e.WorkspaceId, e.ChatContextId, e.RelativePath });
        });

        modelBuilder.Entity<ContextExpandedDir>(entity =>
        {
            entity.HasKey(e => new { e.WorkspaceId, e.RelativePath });
        });

        modelBuilder.Entity<ContextFeatureState>(entity =>
        {
            entity.HasKey(e => new { e.WorkspaceId, e.ChatContextId, e.Feature });
        });
    }
}