using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PhotoManager.Data.Entities;

namespace PhotoManager.Data.Configurations;

/// <summary>Table for <see cref="OpsTranscript"/>.</summary>
internal sealed class OpsTranscriptConfiguration : IEntityTypeConfiguration<OpsTranscript>
{
    public void Configure(EntityTypeBuilder<OpsTranscript> builder)
    {
        builder.ToTable("ops_transcripts");
        builder.HasKey(t => new { t.ReviewId, t.Agent });
        builder.Property(t => t.Messages).HasColumnType("jsonb").IsRequired();
        builder.HasOne<OpsReview>().WithMany().HasForeignKey(t => t.ReviewId).OnDelete(DeleteBehavior.Restrict);
    }
}
