using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PhotoManager.Data.Entities;

namespace PhotoManager.Data.Configurations;

/// <summary>Table and indexes for <see cref="ArchiveCheck"/>.</summary>
internal sealed class ArchiveCheckConfiguration : IEntityTypeConfiguration<ArchiveCheck>
{
    public void Configure(EntityTypeBuilder<ArchiveCheck> builder)
    {
        builder.ToTable("archive_checks");
        builder.HasKey(c => c.PhotoId);

        // Photos are never deleted, so nothing cascades.
        builder.HasOne(c => c.Photo).WithOne().HasForeignKey<ArchiveCheck>(c => c.PhotoId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(c => c.Sha256).HasMaxLength(64).IsFixedLength();
        builder.Property(c => c.FoundSha256).HasMaxLength(64).IsFixedLength();
        builder.Property(c => c.ArchiveETag).HasMaxLength(128);

        // The Actions page reports when checks ran and lists problems.
        builder.HasIndex(c => c.CheckedAt);
        builder.HasIndex(c => new { c.Result, c.CheckedAt });
    }
}
