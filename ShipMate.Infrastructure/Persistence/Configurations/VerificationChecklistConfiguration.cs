using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShipMate.Domain.Entities;
using ShipMate.Infrastructure.Persistence.Conversions;

namespace ShipMate.Infrastructure.Persistence.Configurations;

public class VerificationChecklistConfiguration : IEntityTypeConfiguration<VerificationChecklist>
{
    public void Configure(EntityTypeBuilder<VerificationChecklist> builder)
    {
        builder.ToTable("verification_checklists");

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).HasColumnName("id");

        builder.Property(c => c.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(c => c.MvpSnapshotId).HasColumnName("mvp_snapshot_id");
        builder.Property(c => c.SnapshotVersion).HasColumnName("snapshot_version");
        builder.HasIndex(c => new { c.WorkspaceId, c.SnapshotVersion }).IsUnique();

        builder.Property(c => c.UpdatedAt).HasColumnName("updated_at");
        builder.Property(c => c.CreatedAt).HasColumnName("created_at");

        // A change is saved only if nobody edited the list since it was read, so two people ticking at once
        // can't finish it, or reopen it, without the other seeing it.
        builder.Property(c => c.Revision).HasColumnName("revision").IsConcurrencyToken();

        builder.HasOne(c => c.Workspace)
            .WithMany()
            .HasForeignKey(c => c.WorkspaceId)
            .OnDelete(DeleteBehavior.Cascade);

        // One list for each snapshot; it goes with the snapshot.
        builder.HasOne(c => c.MvpSnapshot)
            .WithOne()
            .HasForeignKey<VerificationChecklist>(c => c.MvpSnapshotId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(c => c.Items)
            .WithOne()
            .HasForeignKey(i => i.ChecklistId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(c => c.Assignments)
            .WithOne()
            .HasForeignKey(a => a.ChecklistId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(c => c.Confirmations)
            .WithOne()
            .HasForeignKey(f => f.ChecklistId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class VerificationChecklistItemConfiguration : IEntityTypeConfiguration<VerificationChecklistItem>
{
    public void Configure(EntityTypeBuilder<VerificationChecklistItem> builder)
    {
        builder.ToTable("verification_checklist_items");

        builder.HasKey(i => new { i.ChecklistId, i.ItemKey });

        builder.Property(i => i.ChecklistId).HasColumnName("checklist_id");
        builder.Property(i => i.ItemKey).HasColumnName("item_key").HasMaxLength(40);

        builder.Property(i => i.Applicable).HasColumnName("applicable");
        builder.Property(i => i.NotApplicableReason).HasColumnName("not_applicable_reason").HasMaxLength(500);

        builder.Property(i => i.Checked).HasColumnName("checked");
        builder.Property(i => i.Note).HasColumnName("note").HasMaxLength(500);
        builder.Property(i => i.CheckedByUserId).HasColumnName("checked_by_user_id");
        builder.Property(i => i.CheckedAt).HasColumnName("checked_at");
    }
}

public class VerificationFeatureAssignmentConfiguration : IEntityTypeConfiguration<VerificationFeatureAssignment>
{
    public void Configure(EntityTypeBuilder<VerificationFeatureAssignment> builder)
    {
        builder.ToTable("verification_feature_assignments");

        builder.HasKey(a => new { a.ChecklistId, a.FeatureId });

        builder.Property(a => a.ChecklistId).HasColumnName("checklist_id");
        builder.Property(a => a.FeatureId).HasColumnName("feature_id").ValueGeneratedNever();

        builder.Property(a => a.ItemKey).HasColumnName("item_key").HasMaxLength(40);
        builder.Property(a => a.AssignedBy).HasColumnName("assigned_by").HasSnakeCaseConversion();
        builder.Property(a => a.AiReason).HasColumnName("ai_reason").HasMaxLength(500);
    }
}

public class VerificationFeatureConfirmationConfiguration : IEntityTypeConfiguration<VerificationFeatureConfirmation>
{
    public void Configure(EntityTypeBuilder<VerificationFeatureConfirmation> builder)
    {
        builder.ToTable("verification_feature_confirmations");

        builder.HasKey(c => new { c.ChecklistId, c.FeatureId, c.UserId });

        builder.Property(c => c.ChecklistId).HasColumnName("checklist_id");
        builder.Property(c => c.FeatureId).HasColumnName("feature_id").ValueGeneratedNever();
        builder.Property(c => c.UserId).HasColumnName("user_id").ValueGeneratedNever();

        builder.Property(c => c.ApprovedSha).HasColumnName("approved_sha").HasMaxLength(64);
        builder.Property(c => c.Note).HasColumnName("note").HasMaxLength(500);
        builder.Property(c => c.ConfirmedAt).HasColumnName("confirmed_at");
    }
}
