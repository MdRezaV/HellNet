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
    public DbSet<UserMessage> UserMessages => Set<UserMessage>();
    public DbSet<AssistantMessage> AssistantMessages => Set<AssistantMessage>();
    public DbSet<UserMessageVariant> UserMessageVariants => Set<UserMessageVariant>();
    public DbSet<AssistantMessageVariant> AssistantMessageVariants => Set<AssistantMessageVariant>();
    public DbSet<ContentBlock> ContentBlocks => Set<ContentBlock>();
    public DbSet<ContextFileState> ContextFileStates => Set<ContextFileState>();
    public DbSet<ContextExpandedDir> ContextExpandedDirs => Set<ContextExpandedDir>();
    public DbSet<MessageFile> MessageFiles => Set<MessageFile>();
    public DbSet<ContextFeatureState> ContextFeatureStates => Set<ContextFeatureState>();
    public DbSet<MessageFeature> MessageFeatures => Set<MessageFeature>();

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
            entity.HasMany(e => e.UserMessages)
                .WithOne(e => e.Context)
                .HasForeignKey(e => e.ContextId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.AssistantMessages)
                .WithOne(e => e.Context)
                .HasForeignKey(e => e.ContextId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.ParentContext)
                .WithMany(e => e.SubTasks)
                .HasForeignKey(e => e.ParentContextId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserMessage>(entity =>
        {
            entity.HasIndex(e => new { e.ContextId, e.OrderIndex }).IsUnique();
            entity.HasMany(e => e.Variants)
                .WithOne(e => e.UserMessage)
                .HasForeignKey(e => e.UserMessageId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AssistantMessage>(entity =>
        {
            entity.HasIndex(e => new { e.ContextId, e.OrderIndex }).IsUnique();
            entity.HasMany(e => e.Variants)
                .WithOne(e => e.AssistantMessage)
                .HasForeignKey(e => e.AssistantMessageId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserMessageVariant>(entity =>
        {
            entity.HasIndex(e => new { e.UserMessageId, e.VariantIndex });
            entity.HasIndex(e => new { e.UserMessageId, e.IsActive });
            entity.HasMany(e => e.Files)
                .WithOne(e => e.UserMessageVariant)
                .HasForeignKey(e => e.UserMessageVariantId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.FeatureStates)
                .WithOne(e => e.UserMessageVariant)
                .HasForeignKey(e => e.UserMessageVariantId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AssistantMessageVariant>(entity =>
        {
            entity.HasIndex(e => new { e.AssistantMessageId, e.VariantIndex });
            entity.HasIndex(e => new { e.AssistantMessageId, e.IsActive });
            entity.HasMany(e => e.ContentBlocks)
                .WithOne(e => e.AssistantMessageVariant)
                .HasForeignKey(e => e.AssistantMessageVariantId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ContentBlock>(entity =>
        {
            entity.HasIndex(e => new { e.AssistantMessageVariantId, e.OrderIndex });
            entity.HasIndex(e => e.BlockType);
            entity.Property(e => e.IsApplied).HasDefaultValue(false);
            entity.Property(e => e.IsExecuted).HasDefaultValue(false);
        });

        modelBuilder.Entity<MessageFile>(entity =>
        {
            entity.HasIndex(e => e.UserMessageVariantId);
            entity.HasIndex(e => new { e.UserMessageVariantId, e.RelativePath }).IsUnique();
            entity.Property(e => e.UserMessageVariantId).IsRequired();
        });

        modelBuilder.Entity<ContextFileState>(entity =>
        {
            entity.HasKey(e => new { e.WorkspaceId, e.RelativePath });
        });

        modelBuilder.Entity<ContextExpandedDir>(entity =>
        {
            entity.HasKey(e => new { e.WorkspaceId, e.RelativePath });
        });

        modelBuilder.Entity<ContextFeatureState>(entity =>
        {
            entity.HasKey(e => new { e.WorkspaceId, e.Feature });
        });

        modelBuilder.Entity<MessageFeature>(entity =>
        {
            entity.HasIndex(e => e.UserMessageVariantId);
            entity.HasIndex(e => new { e.UserMessageVariantId, e.Feature }).IsUnique();
            entity.HasOne(e => e.UserMessageVariant)
                .WithMany(e => e.FeatureStates)
                .HasForeignKey(e => e.UserMessageVariantId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}