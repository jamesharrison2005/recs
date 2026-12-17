using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Recs.Domain.Entities;

namespace Recs.Infrastructure.Persistence.Configurations;

public class ItemReportConfiguration : IEntityTypeConfiguration<ItemReport>
{
    public void Configure(EntityTypeBuilder<ItemReport> builder)
    {
        builder.ToTable("ItemReports");

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id)
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(r => r.ItemId)
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(r => r.ReportType)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(r => r.UserId)
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(r => r.Comment)
            .HasMaxLength(1000);

        builder.Property(r => r.CreatedAt)
            .IsRequired();

        builder.HasOne<Item>()
            .WithMany()
            .HasForeignKey(r => r.ItemId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(r => r.ItemId);
        builder.HasIndex(r => new { r.ItemId, r.ReportType });
    }
}
