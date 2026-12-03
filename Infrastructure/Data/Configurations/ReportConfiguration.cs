
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

public class ReportConfiguration : IEntityTypeConfiguration<Report>
{
    public void Configure(EntityTypeBuilder<Report> builder)
    {
        builder.HasKey(u=>u.GUID);
        builder.Property(t=>t.OutputColumnsJson).IsConcurrencyToken();
        builder.Property(t=>t.ChartsJson).IsConcurrencyToken();
        builder.Property(t=>t.FilterDesignJson).IsConcurrencyToken();
        builder.Property(t=>t.DesignerSettingsJson).IsConcurrencyToken();
        


        builder.HasIndex(u=>u.TargetTableGUID);


        builder.Property(t => t.Name).IsUnicode().HasMaxLength(256).IsRequired();


        builder.Property(t => t.TargetTableGUID).IsRequired();


        builder.Property(t => t.Created).IsRequired();


    }
}

