using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PhotoManager.Data.Entities;

namespace PhotoManager.Data.Configurations;

/// <summary>Table and index for <see cref="ArchiveCheckRead"/>.</summary>
internal sealed class ArchiveCheckReadConfiguration : IEntityTypeConfiguration<ArchiveCheckRead>
{
    public void Configure(EntityTypeBuilder<ArchiveCheckRead> builder)
    {
        builder.ToTable("archive_check_reads");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();

        // Photos are never deleted, so nothing cascades.
        builder.HasOne<Photo>().WithMany().HasForeignKey(r => r.PhotoId).OnDelete(DeleteBehavior.Restrict);

        // The daily limit counts the last 24 hours.
        builder.HasIndex(r => r.ReadAt);
    }
}
