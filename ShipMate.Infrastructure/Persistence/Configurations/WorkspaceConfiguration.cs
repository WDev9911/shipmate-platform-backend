using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;

namespace ShipMate.Infrastructure.Persistence.Configurations;

public class WorkspaceConfiguration : IEntityTypeConfiguration<Workspace>
{
    private static readonly Dictionary<WorkspaceStatus, string> StatusToDb = new()
    {
        [WorkspaceStatus.Active] = "active",
        [WorkspaceStatus.Archived] = "archived"
    };

    public void Configure(EntityTypeBuilder<Workspace> builder)
    {
        builder.ToTable("workspaces");

        builder.HasKey(w => w.Id);
        builder.Property(w => w.Id).HasColumnName("id");

        builder.Property(w => w.OwnerId).HasColumnName("owner_id");
        builder.HasIndex(w => w.OwnerId);

        builder.Property(w => w.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        builder.Property(w => w.VisionPrompt).HasColumnName("vision_prompt").HasColumnType("text").IsRequired();
        builder.Property(w => w.LaunchDeadline).HasColumnName("launch_deadline");

        builder.Property(w => w.Status)
            .HasColumnName("status")
            .HasConversion(v => StatusToDb[v], v => StatusToDb.First(kv => kv.Value == v).Key)
            .HasMaxLength(20)
            .HasDefaultValue(WorkspaceStatus.Active);

        builder.Property(w => w.GitHubRepoOwner).HasColumnName("github_repo_owner").HasMaxLength(100);
        builder.Property(w => w.GitHubRepoName).HasColumnName("github_repo_name").HasMaxLength(100);
        builder.Property(w => w.WebhookSecretEncrypted).HasColumnName("webhook_secret").HasColumnType("text");
        builder.Property(w => w.GitHubInstallationId).HasColumnName("github_installation_id");
        builder.Property(w => w.GitHubRepoIsOrganization)
            .HasColumnName("github_repo_is_organization")
            .HasDefaultValue(false);
        builder.Property(w => w.GitHubMergeGateEnabled)
            .HasColumnName("github_merge_gate_enabled")
            .HasDefaultValue(false);
        builder.Property(w => w.LastAuditedMainSha).HasColumnName("last_audited_main_sha").HasMaxLength(40);
        builder.Property(w => w.GovernanceSuspendedAt).HasColumnName("governance_suspended_at");
        builder.Property(w => w.GovernanceSuspendedReason).HasColumnName("governance_suspended_reason").HasMaxLength(50);
        builder.Property(w => w.DriftConfidenceThreshold)
            .HasColumnName("drift_confidence_threshold")
            .HasColumnType("numeric(4,2)")
            .HasDefaultValue(0.75m)
            // A change is saved only if the value is still the one it was based on, so two racing changes can't both win.
            .IsConcurrencyToken();

        builder.Property(w => w.ComplexityBudgetPerDeveloper)
            .HasColumnName("complexity_budget_per_developer")
            .HasDefaultValue(10);

        builder.Property(w => w.FirstLockedAt).HasColumnName("first_locked_at");
        builder.Property(w => w.LockedDeadline).HasColumnName("locked_deadline");
        builder.Property(w => w.DeadlineChangeCount).HasColumnName("deadline_change_count").HasDefaultValue(0);
        builder.Property(w => w.ShipOwnershipToken).HasColumnName("ship_ownership_token").HasMaxLength(64).IsRequired();

        builder.Property(w => w.CreatedAt).HasColumnName("created_at");
        builder.Property(w => w.UpdatedAt).HasColumnName("updated_at");

        builder.HasOne(w => w.Owner)
            .WithMany()
            .HasForeignKey(w => w.OwnerId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
