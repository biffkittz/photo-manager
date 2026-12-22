using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PhotoManager.Data.Entities;

namespace PhotoManager.Data.Configurations;

/// <summary>Table and index for <see cref="OpsReview"/>.</summary>
internal sealed class OpsReviewConfiguration : IEntityTypeConfiguration<OpsReview>
{
    public void Configure(EntityTypeBuilder<OpsReview> builder)
    {
        builder.ToTable("ops_reviews");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.WorkflowRunId).HasMaxLength(64);
        builder.Property(r => r.RequestedBy).HasMaxLength(100).IsRequired();
        builder.Property(r => r.Summary).HasMaxLength(2000);
        builder.Property(r => r.Model).HasMaxLength(100).IsRequired();
        builder.Property(r => r.CostUsd).HasPrecision(10, 4);
        builder.Property(r => r.Signals).HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb").IsRequired();
        builder.Property(r => r.SecondOpinionRunId).HasMaxLength(64);
        builder.Property(r => r.SecondOpinionRequestedBy).HasMaxLength(100);
        builder.Property(r => r.SecondOpinionModel).HasMaxLength(100);
        builder.Property(r => r.SecondOpinionSummary).HasMaxLength(2000);
        builder.Property(r => r.SecondOpinionCostUsd).HasPrecision(10, 4);

        // Drill records are never deleted, so nothing cascades.
        builder.HasOne<OpsFaultDrill>().WithMany().HasForeignKey(r => r.FaultDrillId).OnDelete(DeleteBehavior.Restrict);

        // The Operations page lists the latest reviews.
        builder.HasIndex(r => r.StartedAt).IsDescending();
    }
}
