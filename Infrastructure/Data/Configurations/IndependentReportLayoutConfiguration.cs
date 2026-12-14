using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

public sealed class IndependentReportLayoutConfiguration : IEntityTypeConfiguration<IndependentReportLayout>
{
    public void Configure(EntityTypeBuilder<IndependentReportLayout> builder)
    {
        builder.ToTable("IndependentReportLayout");
        builder.HasKey(x=>x.GUID);
        builder.HasIndex(x=>x.ReportDesignGuid).IsUnique();
        builder.Property(x=>x.RevisionGuid).IsConcurrencyToken();
        builder.Property(x=>x.SourceStamp).HasMaxLength(64).IsRequired().IsConcurrencyToken();
        builder.Property(x=>x.DocumentJson).IsRequired();
        builder.HasOne<IndependentReportDesign>().WithMany().HasForeignKey(x=>x.ReportDesignGuid).OnDelete(DeleteBehavior.Restrict);
    }
}
