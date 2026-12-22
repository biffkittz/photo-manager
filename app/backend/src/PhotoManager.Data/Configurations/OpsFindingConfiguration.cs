using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PhotoManager.Data.Entities;

namespace PhotoManager.Data.Configurations;

/// <summary>Table and index for <see cref="OpsFinding"/>.</summary>
internal sealed class OpsFindingConfiguration : IEntityTypeConfiguration<OpsFinding>
{
    public void Configure(EntityTypeBuilder<OpsFinding> builder)
    {
        builder.ToTable("ops_findings", t => t.HasCheckConstraint("ck_ops_findings_ordinal", "ordinal > 0"));
        builder.HasKey(f => f.Id);
        builder.Property(f => f.Id).ValueGeneratedNever();
        builder.Property(f => f.Title).HasMaxLength(120).IsRequired();
        builder.Property(f => f.Component).HasMaxLength(60).IsRequired();
        builder.Property(f => f.Hypothesis).HasMaxLength(1200).IsRequired();
        builder.Property(f => f.AgreementComment).HasMaxLength(600);
        builder.HasOne<OpsReview>().WithMany().HasForeignKey(f => f.ReviewId).OnDelete(DeleteBehavior.Restrict);

        // One report per model and review: a retried activity cannot store a finding twice.
        builder.HasIndex(f => new { f.ReviewId, f.Agent, f.Ordinal }).IsUnique();
    }
}
