using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PhotoManager.Data.Entities;

namespace PhotoManager.Data.Configurations;

/// <summary>Table and index for <see cref="DownloadReservation"/>.</summary>
internal sealed class DownloadReservationConfiguration : IEntityTypeConfiguration<DownloadReservation>
{
    public void Configure(EntityTypeBuilder<DownloadReservation> builder)
    {
        builder.ToTable("download_reservations", t => t.HasCheckConstraint("ck_download_reservations_photos", "photos > 0"));
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();

        // Download records are never deleted, so nothing cascades.
        builder.HasOne<PreparedDownload>().WithMany().HasForeignKey(r => r.DownloadId).OnDelete(DeleteBehavior.Restrict);

        // The daily limit counts the last 24 hours.
        builder.HasIndex(r => r.ReservedAt);
    }
}
