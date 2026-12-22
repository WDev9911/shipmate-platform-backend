using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShipMate.Domain.Entities;

namespace ShipMate.Infrastructure.Persistence.Configurations;

public class VerificationNeedsFixConfiguration : IEntityTypeConfiguration<VerificationNeedsFix>
{
    public void Configure(EntityTypeBuilder<VerificationNeedsFix> builder)
    {
        builder.ToTable("verification_needs_fix");

        builder.HasKey(n => n.Id);
        builder.Property(n => n.Id).HasColumnName("id");

        builder.Property(n => n.WorkspaceId).HasColumnName("workspace_id");
        builder.HasIndex(n => n.WorkspaceId);

        // A feature keeps only its newest report, so two people reporting it at once can't both succeed.
        builder.Property(n => n.FeatureId).HasColumnName("feature_id");
        builder.HasIndex(n => n.FeatureId).IsUnique();

        builder.Property(n => n.ReportedByUserId).HasColumnName("reported_by_user_id");
        builder.Property(n => n.Note).HasColumnName("note").HasMaxLength(VerificationNeedsFix.MaximumTextLength);
        builder.Property(n => n.ReportedAt).HasColumnName("reported_at");
        builder.Property(n => n.ApprovedSha).HasColumnName("approved_sha").HasMaxLength(VerificationNeedsFix.ApprovedShaMaxLength);

        builder.Property(n => n.DismissedByUserId).HasColumnName("dismissed_by_user_id");
        builder.Property(n => n.DismissedReason).HasColumnName("dismissed_reason").HasMaxLength(VerificationNeedsFix.MaximumTextLength);
        builder.Property(n => n.DismissedAt).HasColumnName("dismissed_at");
        builder.Property(n => n.DismissedBySelf).HasColumnName("dismissed_by_self");

        builder.Property(n => n.Revision).HasColumnName("revision").IsConcurrencyToken();
        builder.Property(n => n.CreatedAt).HasColumnName("created_at");

        builder.HasOne(n => n.Workspace)
            .WithMany()
            .HasForeignKey(n => n.WorkspaceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
