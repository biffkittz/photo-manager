using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PhotoManager.Data.Entities;

namespace PhotoManager.Data.Configurations;

/// <summary>Table and index for <see cref="OpsReviewRun"/>.</summary>
internal sealed class OpsReviewRunConfiguration : IEntityTypeConfiguration<OpsReviewRun>
{
    public void Configure(EntityTypeBuilder<OpsReviewRun> builder)
    {
        builder.ToTable("ops_review_runs");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.HasOne<OpsReview>().WithMany().HasForeignKey(r => r.ReviewId).OnDelete(DeleteBehavior.Restrict);

        // The daily limits count the last 24 hours.
        builder.HasIndex(r => new { r.Agent, r.StartedAt });
    }
}
