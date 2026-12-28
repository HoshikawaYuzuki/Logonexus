using System.Text.Json;
using Logonexus.Core.Models;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NpgsqlTypes;

namespace Logonexus.Api.Data;

public partial class LogonexusDbContext : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>
{
    public LogonexusDbContext(DbContextOptions<LogonexusDbContext> options) : base(options)
    {
    }

    // ---- Workspace & Productivity ----
    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<WorkspaceMember> WorkspaceMembers => Set<WorkspaceMember>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<TaskItem> TaskItems => Set<TaskItem>();
    public DbSet<TaskChecklistItem> TaskChecklistItems => Set<TaskChecklistItem>();
    public DbSet<Note> Notes => Set<Note>();
    public DbSet<CalendarEvent> CalendarEvents => Set<CalendarEvent>();

    // ---- Documents & Grounded Provenance ----
    public DbSet<DocumentCollection> DocumentCollections => Set<DocumentCollection>();
    public DbSet<SourceFile> SourceFiles => Set<SourceFile>();
    public DbSet<DocumentChunk> DocumentChunks => Set<DocumentChunk>();
    public DbSet<SegmentSourceSpan> SegmentSourceSpans => Set<SegmentSourceSpan>();

    // ---- Background Jobs ----
    public DbSet<ProcessingJob> ProcessingJobs => Set<ProcessingJob>();

    // ---- Knowledge ----
    public DbSet<KnowledgeEntity> KnowledgeEntities => Set<KnowledgeEntity>();
    public DbSet<KnowledgeFact> KnowledgeFacts => Set<KnowledgeFact>();

    // ---- AI Quota & Audit (ADR-004, ADR-010) ----
    public DbSet<UserAiQuota> UserAiQuotas => Set<UserAiQuota>();
    public DbSet<WorkspaceAiQuota> WorkspaceAiQuotas => Set<WorkspaceAiQuota>();
    public DbSet<AiUsageAuditLog> AiUsageAuditLogs => Set<AiUsageAuditLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ConfigureTaskCollaboration();
        modelBuilder.ApplyConfiguration(new NoteRevisionConfiguration());
        modelBuilder.Entity<Note>().Property(n => n.UpdatedAt).IsConcurrencyToken();

        var stringListConverter = new ValueConverter<List<string>, string>(
            v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            v => string.IsNullOrWhiteSpace(v)
                ? new List<string>()
                : JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>());

        var stringListComparer = new ValueComparer<List<string>>(
            (c1, c2) => (c1 ?? new List<string>()).SequenceEqual(c2 ?? new List<string>(), StringComparer.Ordinal),
            c => c.Aggregate(0, (acc, item) => HashCode.Combine(acc, StringComparer.Ordinal.GetHashCode(item))),
            c => c.ToList());

        var floatArrayComparer = new ValueComparer<float[]?>(
            (a, b) => ReferenceEquals(a, b) || (a != null && b != null && a.SequenceEqual(b)),
            a => a == null ? 0 : a.Aggregate(0, (acc, x) => HashCode.Combine(acc, x.GetHashCode())),
            a => a == null ? null : (float[])a.Clone());

        var isNpgsql = Database.IsNpgsql();

        // ---- ApplicationUser ----
        modelBuilder.Entity<ApplicationUser>(b =>
        {
            b.HasIndex(u => u.AccountId).IsUnique();
            b.ToTable("AspNetUsers", table => table.HasCheckConstraint(
                "CK_AspNetUsers_AccountId", "\"AccountId\" BETWEEN 10000000 AND 99999999"));
            b.Property(u => u.DisplayName).HasMaxLength(256);
            b.Property(u => u.IsAiAccessEnabled).HasDefaultValue(true).IsRequired();
            b.Property(u => u.CreatedAt).HasDefaultValueSql("now()");
        });

        // ---- Workspace ----
        modelBuilder.Entity<Workspace>(b =>
        {
            b.HasKey(w => w.Id);
            b.Property(w => w.Name).HasMaxLength(200).IsRequired();
            b.Property(w => w.IsPersonal).HasDefaultValue(true).IsRequired();
            b.Property(w => w.CreatedAt).HasDefaultValueSql("now()");
            b.Property(w => w.UpdatedAt).HasDefaultValueSql("now()");
            b.HasIndex(w => w.OwnerId);
            b.HasIndex(w => w.OwnerId)
                .IsUnique()
                .HasFilter("\"IsPersonal\" = true")
                .HasDatabaseName("IX_Workspaces_OwnerId_IsPersonal");
            b.HasOne<ApplicationUser>()
             .WithMany()
             .HasForeignKey(w => w.OwnerId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        // ---- WorkspaceMember ----
        modelBuilder.Entity<WorkspaceMember>(b =>
        {
            b.HasKey(m => m.Id);
            b.Property(m => m.Role).HasConversion<string>().HasMaxLength(32).IsRequired();
            b.Property(m => m.JoinedAt).HasDefaultValueSql("now()");
            b.HasIndex(m => new { m.WorkspaceId, m.UserId }).IsUnique();
            b.HasIndex(m => m.UserId);
            b.HasOne(m => m.Workspace)
             .WithMany(w => w.Members)
             .HasForeignKey(m => m.WorkspaceId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne<ApplicationUser>()
             .WithMany()
             .HasForeignKey(m => m.UserId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        // ---- Project ----
        modelBuilder.Entity<Project>(b =>
        {
            b.HasKey(p => p.Id);
            b.Property(p => p.Title).HasMaxLength(256).IsRequired();
            b.Property(p => p.Description).HasMaxLength(2000);
            b.Property(p => p.Color).HasMaxLength(32);
            b.Property(p => p.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            b.Property(p => p.CreatedAt).HasDefaultValueSql("now()");
            b.Property(p => p.UpdatedAt).HasDefaultValueSql("now()");
            b.HasIndex(p => new { p.WorkspaceId, p.Status });
            b.HasIndex(p => p.OwnerId);
            b.HasOne(p => p.Workspace)
             .WithMany(w => w.Projects)
             .HasForeignKey(p => p.WorkspaceId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne<ApplicationUser>()
             .WithMany()
             .HasForeignKey(p => p.OwnerId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        // ---- TaskItem ----
        modelBuilder.Entity<TaskItem>(b =>
        {
            b.HasKey(t => t.Id);
            b.Property(t => t.Title).HasMaxLength(300).IsRequired();
            b.Property(t => t.Description).HasMaxLength(8000);
            b.Property(t => t.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            b.Property(t => t.Priority).HasConversion<string>().HasMaxLength(32).IsRequired();
            b.Property(t => t.Tags)
             .HasConversion(stringListConverter, stringListComparer)
             .HasColumnType("jsonb");
            b.Property(t => t.CreatedAt).HasDefaultValueSql("now()");
            b.Property(t => t.UpdatedAt).HasDefaultValueSql("now()");
            b.HasIndex(t => new { t.WorkspaceId, t.Status });
            b.HasIndex(t => new { t.OwnerId, t.DueAt });
            b.HasIndex(t => t.ProjectId);
            b.HasIndex(t => t.AssigneeUserId);
            b.HasOne(t => t.Workspace)
             .WithMany(w => w.Tasks)
             .HasForeignKey(t => t.WorkspaceId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(t => t.Project)
             .WithMany(p => p.Tasks)
             .HasForeignKey(t => t.ProjectId)
             .OnDelete(DeleteBehavior.SetNull);
            b.HasOne<ApplicationUser>()
             .WithMany()
             .HasForeignKey(t => t.OwnerId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne<ApplicationUser>()
             .WithMany()
             .HasForeignKey(t => t.AssigneeUserId)
             .OnDelete(DeleteBehavior.SetNull);
        });

        // ---- TaskChecklistItem ----
        modelBuilder.Entity<TaskChecklistItem>(b =>
        {
            b.HasKey(c => c.Id);
            b.Property(c => c.Title).HasMaxLength(300).IsRequired();
            b.Property(c => c.IsDone).HasDefaultValue(false).IsRequired();
            b.HasIndex(c => new { c.TaskItemId, c.OrderIndex });
            b.HasOne(c => c.TaskItem)
             .WithMany(t => t.ChecklistItems)
             .HasForeignKey(c => c.TaskItemId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        // ---- Note ----
        modelBuilder.Entity<Note>(b =>
        {
            b.HasKey(n => n.Id);
            b.Property(n => n.Title).HasMaxLength(300).IsRequired();
            b.Property(n => n.Content).IsRequired();
            b.Property(n => n.Tags)
             .HasConversion(stringListConverter, stringListComparer)
             .HasColumnType("jsonb");
            b.Property(n => n.IsPinned).HasDefaultValue(false).IsRequired();
            b.Property(n => n.EmbeddingModel).HasMaxLength(128);
            if (isNpgsql)
            {
                b.Property(n => n.Embedding).HasColumnType("real[]").Metadata.SetValueComparer(floatArrayComparer);
                b.Property<NpgsqlTsVector>("SearchVector")
                    .HasColumnType("tsvector")
                    .HasComputedColumnSql("to_tsvector('simple', coalesce(\"Title\", '') || ' ' || coalesce(\"Content\", ''))", stored: true)
                    .IsRequired();
                b.HasIndex("SearchVector").HasMethod("GIN");
            }
            else
            {
                b.Property(n => n.Embedding).HasConversion(
                    v => v == null ? null : JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => string.IsNullOrWhiteSpace(v) ? null : JsonSerializer.Deserialize<float[]>(v, (JsonSerializerOptions?)null),
                    floatArrayComparer);
            }
            b.Property(n => n.CreatedAt).HasDefaultValueSql("now()");
            b.Property(n => n.UpdatedAt).HasDefaultValueSql("now()");
            b.HasIndex(n => new { n.WorkspaceId, n.UpdatedAt });
            b.HasIndex(n => n.OwnerId);
            b.HasOne(n => n.Workspace)
             .WithMany(w => w.Notes)
             .HasForeignKey(n => n.WorkspaceId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(n => n.Project)
             .WithMany(p => p.Notes)
             .HasForeignKey(n => n.ProjectId)
             .OnDelete(DeleteBehavior.SetNull);
            b.HasOne<ApplicationUser>()
             .WithMany()
             .HasForeignKey(n => n.OwnerId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        // ---- CalendarEvent ----
        modelBuilder.Entity<CalendarEvent>(b =>
        {
            b.ToTable(t =>
            {
                t.HasCheckConstraint("CK_CalendarEvents_NotSelf", "\"ParentEventId\" <> \"Id\"");
                t.HasCheckConstraint("CK_CalendarEvents_EndAt_Gte_StartAt", "\"EndAt\" >= \"StartAt\"");
            });
            b.HasKey(e => e.Id);
            b.Property(e => e.Title).HasMaxLength(300).IsRequired();
            b.Property(e => e.Description).HasMaxLength(2000);
            b.Property(e => e.AllDay).HasDefaultValue(false).IsRequired();
            b.Property(e => e.CreatedAt).HasDefaultValueSql("now()");
            b.Property(e => e.UpdatedAt).HasDefaultValueSql("now()");
            b.HasAlternateKey(e => new { e.Id, e.WorkspaceId });
            b.HasOne(e => e.ParentEvent).WithMany(e => e.Children)
                .HasForeignKey(e => new { e.ParentEventId, e.WorkspaceId })
                .HasPrincipalKey(e => new { e.Id, e.WorkspaceId }).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(e => new { e.WorkspaceId, e.StartAt, e.EndAt });
            b.HasIndex(e => e.OwnerId);
            b.HasOne(e => e.Workspace)
             .WithMany(w => w.CalendarEvents)
             .HasForeignKey(e => e.WorkspaceId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(e => e.Project)
             .WithMany()
             .HasForeignKey(e => e.ProjectId)
             .OnDelete(DeleteBehavior.SetNull);
            b.HasOne(e => e.TaskItem)
             .WithMany()
             .HasForeignKey(e => e.TaskItemId)
             .OnDelete(DeleteBehavior.SetNull);
            b.HasOne<ApplicationUser>()
             .WithMany()
             .HasForeignKey(e => e.OwnerId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        // ---- DocumentCollection ----
        modelBuilder.Entity<DocumentCollection>(b =>
        {
            b.HasKey(d => d.Id);
            b.Property(d => d.Title).HasMaxLength(512).IsRequired();
            b.Property(d => d.CombinedRawContent).IsRequired();
            b.Property(d => d.SourceCount).HasDefaultValue(1).IsRequired();
            b.Property(d => d.SourceManifestHash).HasMaxLength(64).IsRequired(false);
            b.Property(d => d.IsSourceLocked).HasDefaultValue(false).IsRequired();
            b.Property(d => d.IsSourceMappingComplete).HasDefaultValue(true).IsRequired();
            b.Property(d => d.ProcessingStatus).HasConversion<string>().HasMaxLength(32).IsRequired();
            b.Property(d => d.CreatedAt).HasDefaultValueSql("now()");
            b.Property(d => d.UpdatedAt).HasDefaultValueSql("now()");
            b.HasIndex(d => d.WorkspaceId);
            b.HasIndex(d => d.OwnerId);
            b.HasOne(d => d.Workspace)
             .WithMany(w => w.DocumentCollections)
             .HasForeignKey(d => d.WorkspaceId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(d => d.Project)
             .WithMany()
             .HasForeignKey(d => d.ProjectId)
             .OnDelete(DeleteBehavior.SetNull);
            b.HasOne<ApplicationUser>()
             .WithMany()
             .HasForeignKey(d => d.OwnerId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        // ---- SourceFile ----
        modelBuilder.Entity<SourceFile>(b =>
        {
            b.HasKey(sf => sf.Id);
            b.HasAlternateKey(sf => new { sf.Id, sf.DocumentCollectionId });
            b.Property(sf => sf.OriginalFileName).HasMaxLength(256).IsRequired();
            b.Property(sf => sf.DisplayName).HasMaxLength(256).IsRequired();
            b.Property(sf => sf.MimeType).HasMaxLength(128).IsRequired();
            b.Property(sf => sf.Format).HasConversion<string>().HasMaxLength(32).IsRequired();
            b.Property(sf => sf.StorageKey).HasMaxLength(512);
            b.Property(sf => sf.ContentHash).HasMaxLength(64).IsRequired();
            b.Property(sf => sf.NormalizedContent).IsRequired();
            b.Property(sf => sf.ExtractionStatus).HasConversion<string>().HasMaxLength(32).IsRequired();
            b.Property(sf => sf.CreatedAt).HasDefaultValueSql("now()");
            b.Property(sf => sf.UpdatedAt).HasDefaultValueSql("now()");
            b.HasIndex(sf => new { sf.DocumentCollectionId, sf.SortOrder }).IsUnique();
            b.HasIndex(sf => new { sf.DocumentCollectionId, sf.OriginalOrder });
            b.HasIndex(sf => sf.OwnerId);
            b.HasOne<ApplicationUser>()
             .WithMany()
             .HasForeignKey(sf => sf.OwnerId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(sf => sf.DocumentCollection)
             .WithMany(d => d.SourceFiles)
             .HasForeignKey(sf => sf.DocumentCollectionId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        // ---- DocumentChunk ----
        modelBuilder.Entity<DocumentChunk>(b =>
        {
            b.HasKey(c => c.Id);
            b.HasAlternateKey(c => new { c.Id, c.DocumentCollectionId });
            b.Property(c => c.StableId).HasMaxLength(64).IsRequired();
            b.HasIndex(c => c.StableId).IsUnique();
            b.HasIndex(c => new { c.DocumentCollectionId, c.Order }).IsUnique();
            b.Property(c => c.Content).IsRequired();
            b.Property(c => c.EmbeddingModel).HasMaxLength(128);
            if (isNpgsql)
            {
                b.Property(c => c.Embedding).HasColumnType("real[]").Metadata.SetValueComparer(floatArrayComparer);
                b.Property<NpgsqlTsVector>("SearchVector")
                    .HasColumnType("tsvector")
                    .HasComputedColumnSql("to_tsvector('simple', coalesce(\"Content\", ''))", stored: true)
                    .IsRequired();
                b.HasIndex("SearchVector").HasMethod("GIN");
            }
            else
            {
                b.Property(c => c.Embedding).HasConversion(
                    v => v == null ? null : JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => string.IsNullOrWhiteSpace(v) ? null : JsonSerializer.Deserialize<float[]>(v, (JsonSerializerOptions?)null),
                    floatArrayComparer);
            }
            b.HasOne(c => c.DocumentCollection)
             .WithMany(d => d.Chunks)
             .HasForeignKey(c => c.DocumentCollectionId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        // ---- SegmentSourceSpan (Composite FKs guarantee same-collection integrity) ----
        modelBuilder.Entity<SegmentSourceSpan>(b =>
        {
            b.HasKey(sp => sp.Id);
            b.HasIndex(sp => new { sp.ChunkId, sp.SpanOrder }).IsUnique();
            b.HasIndex(sp => sp.SourceFileId);
            b.HasOne(sp => sp.Chunk)
             .WithMany(c => c.SourceSpans)
             .HasForeignKey(sp => new { sp.ChunkId, sp.DocumentCollectionId })
             .HasPrincipalKey(c => new { c.Id, c.DocumentCollectionId })
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(sp => sp.SourceFile)
             .WithMany(sf => sf.ChunkSpans)
             .HasForeignKey(sp => new { sp.SourceFileId, sp.DocumentCollectionId })
             .HasPrincipalKey(sf => new { sf.Id, sf.DocumentCollectionId })
             .OnDelete(DeleteBehavior.Cascade);
        });

        // ---- ProcessingJob ----
        modelBuilder.Entity<ProcessingJob>(b =>
        {
            b.ToTable(t =>
            {
                t.HasCheckConstraint("CK_ProcessingJobs_MaxTotalTokens_Positive", "\"MaxTotalTokens\" > 0");
                t.HasCheckConstraint("CK_ProcessingJobs_MaxRequests_Positive", "\"MaxRequests\" > 0");
                t.HasCheckConstraint("CK_ProcessingJobs_BudgetRevision_NonNegative", "\"BudgetRevision\" >= 0");
            });
            b.HasKey(j => j.Id);
            b.Property(j => j.JobType).HasConversion<string>().HasMaxLength(32).IsRequired();
            b.Property(j => j.Provider).HasMaxLength(64).IsRequired();
            b.Property(j => j.Model).HasMaxLength(128).IsRequired();
            b.Property(j => j.ActualModel).HasMaxLength(128);
            b.Property(j => j.RequestCount).HasDefaultValue(0);
            b.Property(j => j.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            b.Property(j => j.TotalItems).HasDefaultValue(0);
            b.Property(j => j.CompletedItems).HasDefaultValue(0);
            b.Property(j => j.PromptTokens).HasDefaultValue(0);
            b.Property(j => j.CompletionTokens).HasDefaultValue(0);
            b.Property(j => j.TotalTokens).HasDefaultValue(0);
            b.Property(j => j.MaxTotalTokens).HasDefaultValue(100_000).HasSentinel(0).IsRequired();
            b.Property(j => j.MaxRequests).HasDefaultValue(200).HasSentinel(0).IsRequired();
            b.Property(j => j.BudgetRevision).HasDefaultValue(0L).IsRequired();
            b.Property(j => j.TransientRetryCount).HasDefaultValue(0).IsRequired();
            b.Property(j => j.RepairCount).HasDefaultValue(0).IsRequired();
            b.Property(j => j.ErrorCode).HasMaxLength(64).HasDefaultValue((string?)null).IsRequired(false);
            b.Property(j => j.ProcessingDurationMs).HasDefaultValue((long?)null).IsRequired(false);
            b.Property(j => j.ActiveClaimId).IsRequired(false);
            b.Property(j => j.SourceManifestHash).HasMaxLength(64).IsRequired(false);
            b.Property(j => j.CreatedAt).HasDefaultValueSql("now()");
            b.Property(j => j.UpdatedAt).HasDefaultValueSql("now()");
            b.HasIndex(j => j.OwnerId);
            b.HasIndex(j => j.WorkspaceId);
            b.HasIndex(j => j.Status);
            b.HasOne<ApplicationUser>()
             .WithMany()
             .HasForeignKey(j => j.OwnerId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(j => j.Workspace)
             .WithMany()
             .HasForeignKey(j => j.WorkspaceId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(j => j.DocumentCollection)
             .WithMany()
             .HasForeignKey(j => j.DocumentCollectionId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        // ---- KnowledgeEntity ----
        modelBuilder.Entity<KnowledgeEntity>(b =>
        {
            b.HasKey(e => e.Id);
            b.Property(e => e.CanonicalName).HasMaxLength(256).IsRequired();
            b.Property(e => e.NormalizedName).HasMaxLength(256).IsRequired();
            b.Property(e => e.Category).HasConversion<string>().HasMaxLength(32).IsRequired();
            b.Property(e => e.Summary).HasMaxLength(1000);
            b.Property(e => e.Origin).HasConversion<string>().HasMaxLength(32).IsRequired();
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            b.Property(e => e.ConflictDetails).HasMaxLength(1000);
            b.Property(e => e.EvidenceChunkStableId).HasMaxLength(64);
            b.Property(e => e.EvidenceQuote).HasMaxLength(500);
            b.Property(e => e.Version).IsConcurrencyToken().HasDefaultValue(1).IsRequired();
            b.Property(e => e.Aliases)
             .HasConversion(stringListConverter, stringListComparer)
             .HasColumnType("jsonb");
            b.Property(e => e.CreatedAt).HasDefaultValueSql("now()");
            b.Property(e => e.UpdatedAt).HasDefaultValueSql("now()");
            b.HasIndex(e => new { e.DocumentCollectionId, e.NormalizedName }).IsUnique();
            b.HasIndex(e => e.WorkspaceId);
            b.HasIndex(e => e.OwnerId);
            b.HasOne<ApplicationUser>()
             .WithMany()
             .HasForeignKey(e => e.OwnerId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(e => e.Workspace)
             .WithMany()
             .HasForeignKey(e => e.WorkspaceId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(e => e.DocumentCollection)
             .WithMany(d => d.KnowledgeEntities)
             .HasForeignKey(e => e.DocumentCollectionId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(e => e.Note)
             .WithMany()
             .HasForeignKey(e => e.NoteId)
             .OnDelete(DeleteBehavior.SetNull);
            b.HasOne(e => e.EvidenceChunk)
             .WithMany()
             .HasForeignKey(e => e.EvidenceChunkId)
             .OnDelete(DeleteBehavior.SetNull);
        });

        // ---- KnowledgeFact ----
        modelBuilder.Entity<KnowledgeFact>(b =>
        {
            b.HasKey(f => f.Id);
            b.Property(f => f.FactKey).HasMaxLength(256).IsRequired();
            b.Property(f => f.NormalizedFactKey).HasMaxLength(256).IsRequired();
            b.Property(f => f.FactType).HasConversion<string>().HasMaxLength(32).IsRequired();
            b.Property(f => f.Summary).HasMaxLength(1000).IsRequired();
            b.Property(f => f.Origin).HasConversion<string>().HasMaxLength(32).IsRequired();
            b.Property(f => f.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            b.Property(f => f.ConflictDetails).HasMaxLength(1000);
            b.Property(f => f.EvidenceChunkStableId).HasMaxLength(64);
            b.Property(f => f.EvidenceQuote).HasMaxLength(500);
            b.Property(f => f.Version).IsConcurrencyToken().HasDefaultValue(1).IsRequired();
            b.Property(f => f.CreatedAt).HasDefaultValueSql("now()");
            b.Property(f => f.UpdatedAt).HasDefaultValueSql("now()");
            b.HasIndex(f => new { f.DocumentCollectionId, f.NormalizedFactKey }).IsUnique();
            b.HasIndex(f => f.WorkspaceId);
            b.HasIndex(f => f.OwnerId);
            b.HasOne<ApplicationUser>()
             .WithMany()
             .HasForeignKey(f => f.OwnerId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(f => f.Workspace)
             .WithMany()
             .HasForeignKey(f => f.WorkspaceId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(f => f.DocumentCollection)
             .WithMany(d => d.KnowledgeFacts)
             .HasForeignKey(f => f.DocumentCollectionId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(f => f.Note)
             .WithMany()
             .HasForeignKey(f => f.NoteId)
             .OnDelete(DeleteBehavior.SetNull);
            b.HasOne(f => f.EvidenceChunk)
             .WithMany()
             .HasForeignKey(f => f.EvidenceChunkId)
             .OnDelete(DeleteBehavior.SetNull);
            b.HasOne(f => f.ConvertedTaskItem)
             .WithMany()
             .HasForeignKey(f => f.ConvertedTaskItemId)
             .OnDelete(DeleteBehavior.SetNull);
        });

        // ---- UserAiQuota ----
        modelBuilder.Entity<UserAiQuota>(b =>
        {
            b.ToTable(t =>
            {
                t.HasCheckConstraint("CK_UserAiQuotas_DailyRequestsUsed_NonNegative", "\"DailyRequestsUsed\" >= 0");
                t.HasCheckConstraint("CK_UserAiQuotas_DailyTokensUsed_NonNegative", "\"DailyTokensUsed\" >= 0");
                t.HasCheckConstraint("CK_UserAiQuotas_DailyRequestsLimit_Positive", "\"DailyRequestsLimit\" > 0");
                t.HasCheckConstraint("CK_UserAiQuotas_DailyTokensLimit_Positive", "\"DailyTokensLimit\" > 0");
                t.HasCheckConstraint("CK_UserAiQuotas_MaxActiveJobsPerUser_Positive", "\"MaxActiveJobsPerUser\" > 0");
            });
            b.HasKey(q => q.Id);
            b.HasIndex(q => q.UserId).IsUnique();
            b.Property(q => q.DailyRequestsUsed).HasDefaultValue(0).IsRequired();
            b.Property(q => q.DailyTokensUsed).HasDefaultValue(0).IsRequired();
            b.Property(q => q.DailyRequestsLimit).HasDefaultValue(200).IsRequired();
            b.Property(q => q.DailyTokensLimit).HasDefaultValue(200_000).IsRequired();
            b.Property(q => q.MaxActiveJobsPerUser).HasDefaultValue(2).IsRequired();
            b.Property(q => q.UpdatedAt).HasDefaultValueSql("now()");
            b.HasOne<ApplicationUser>()
             .WithMany()
             .HasForeignKey(q => q.UserId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        // ---- WorkspaceAiQuota (ADR-010) ----
        modelBuilder.Entity<WorkspaceAiQuota>(b =>
        {
            b.ToTable(t =>
            {
                t.HasCheckConstraint("CK_WorkspaceAiQuotas_DailyRequestsUsed_NonNegative", "\"DailyRequestsUsed\" >= 0");
                t.HasCheckConstraint("CK_WorkspaceAiQuotas_DailyTokensUsed_NonNegative", "\"DailyTokensUsed\" >= 0");
                t.HasCheckConstraint("CK_WorkspaceAiQuotas_DailyRequestsLimit_Positive", "\"DailyRequestsLimit\" > 0");
                t.HasCheckConstraint("CK_WorkspaceAiQuotas_DailyTokensLimit_Positive", "\"DailyTokensLimit\" > 0");
            });
            b.HasKey(q => q.Id);
            b.HasIndex(q => q.WorkspaceId).IsUnique();
            b.Property(q => q.DailyRequestsUsed).HasDefaultValue(0).IsRequired();
            b.Property(q => q.DailyTokensUsed).HasDefaultValue(0).IsRequired();
            b.Property(q => q.DailyRequestsLimit).HasDefaultValue(500).IsRequired();
            b.Property(q => q.DailyTokensLimit).HasDefaultValue(500_000).IsRequired();
            b.Property(q => q.UpdatedAt).HasDefaultValueSql("now()");
            b.HasOne<Core.Models.Workspace>()
             .WithMany()
             .HasForeignKey(q => q.WorkspaceId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        // ---- AiUsageAuditLog ----
        modelBuilder.Entity<AiUsageAuditLog>(b =>
        {
            b.HasKey(l => l.Id);
            b.Property(l => l.OperationType).HasMaxLength(64).IsRequired();
            b.Property(l => l.Provider).HasMaxLength(32).IsRequired();
            b.Property(l => l.Model).HasMaxLength(128).IsRequired();
            b.Property(l => l.ErrorCode).HasMaxLength(64);
            b.Property(l => l.ClientIp).HasMaxLength(64);
            b.Property(l => l.CreatedAt).HasDefaultValueSql("now()");
            b.HasIndex(l => new { l.UserId, l.CreatedAt });
            b.HasIndex(l => new { l.WorkspaceId, l.CreatedAt });
            b.HasIndex(l => l.JobId);
            b.HasOne<ApplicationUser>()
             .WithMany()
             .HasForeignKey(l => l.UserId)
             .OnDelete(DeleteBehavior.Cascade);
            b.HasOne<Core.Models.Workspace>()
             .WithMany()
             .HasForeignKey(l => l.WorkspaceId)
             .OnDelete(DeleteBehavior.SetNull);
            b.HasOne<ProcessingJob>()
             .WithMany()
             .HasForeignKey(l => l.JobId)
             .OnDelete(DeleteBehavior.SetNull);
        });
    }
}
