using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PhotoManager.Data.Entities;

namespace PhotoManager.Data.Configurations;

/// <summary>Table and index for <see cref="OpsFaultDrill"/>.</summary>
internal sealed class OpsFaultDrillConfiguration : IEntityTypeConfiguration<OpsFaultDrill>
{
    public void Configure(EntityTypeBuilder<OpsFaultDrill> builder)
    {
        // A drill always ends: at most an hour after it starts (FaultScenarios.MaxMinutes).
        builder.ToTable("ops_fault_drills", t => t.HasCheckConstraint(
            "ck_ops_fault_drills_duration",
            "ends_at > started_at AND ends_at <= started_at + interval '60 minutes'"));
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.StartedBy).HasMaxLength(100).IsRequired();
        builder.Property(d => d.StoppedBy).HasMaxLength(100);

        // The canary and the Operations page look up the drill running now.
        builder.HasIndex(d => d.EndsAt);
    }
}
