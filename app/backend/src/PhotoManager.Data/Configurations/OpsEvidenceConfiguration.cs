using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PhotoManager.Data.Entities;

namespace PhotoManager.Data.Configurations;

/// <summary>Table and index for <see cref="OpsEvidence"/>.</summary>
internal sealed class OpsEvidenceConfiguration : IEntityTypeConfiguration<OpsEvidence>
{
    public void Configure(EntityTypeBuilder<OpsEvidence> builder)
    {
        builder.ToTable("ops_evidence", t => t.HasCheckConstraint("ck_ops_evidence_ordinal", "ordinal > 0"));
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Source).HasMaxLength(60).IsRequired();
        builder.Property(e => e.Title).HasMaxLength(200).IsRequired();
        builder.Property(e => e.Detail).IsRequired();
        builder.Property(e => e.Link).HasMaxLength(1000);
        builder.HasOne<OpsReview>().WithMany().HasForeignKey(e => e.ReviewId).OnDelete(DeleteBehavior.Restrict);

        // Models cite evidence by ordinal; a retried activity finds what it already stored.
        builder.HasIndex(e => new { e.ReviewId, e.Ordinal }).IsUnique();
    }
}
