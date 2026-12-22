using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PhotoManager.Data.Entities;

namespace PhotoManager.Data.Configurations;

/// <summary>Table and index for <see cref="OpsReviewEvent"/>.</summary>
internal sealed class OpsReviewEventConfiguration : IEntityTypeConfiguration<OpsReviewEvent>
{
    public void Configure(EntityTypeBuilder<OpsReviewEvent> builder)
    {
        builder.ToTable("ops_review_events");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).UseIdentityAlwaysColumn();
        builder.Property(e => e.Message).HasMaxLength(500).IsRequired();
        builder.HasOne<OpsReview>().WithMany().HasForeignKey(e => e.ReviewId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(e => new { e.ReviewId, e.Id });
    }
}
