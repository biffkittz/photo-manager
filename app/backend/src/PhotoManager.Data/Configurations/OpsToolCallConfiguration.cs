using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PhotoManager.Data.Entities;

namespace PhotoManager.Data.Configurations;

/// <summary>Table and indexes for <see cref="OpsToolCall"/>.</summary>
internal sealed class OpsToolCallConfiguration : IEntityTypeConfiguration<OpsToolCall>
{
    public void Configure(EntityTypeBuilder<OpsToolCall> builder)
    {
        builder.ToTable("ops_tool_calls", t => t.HasCheckConstraint("ck_ops_tool_calls_ordinal", "ordinal > 0"));
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.CallId).HasMaxLength(100).IsRequired();
        builder.Property(c => c.Name).HasMaxLength(60).IsRequired();
        builder.Property(c => c.Arguments).HasMaxLength(2000).IsRequired();
        builder.HasOne<OpsReview>().WithMany().HasForeignKey(c => c.ReviewId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(c => new { c.ReviewId, c.Ordinal }).IsUnique();
        builder.HasIndex(c => new { c.ReviewId, c.Agent, c.Generation, c.Round });
    }
}
