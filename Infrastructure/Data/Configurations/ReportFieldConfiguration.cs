
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

public class ReportFieldConfiguration : IEntityTypeConfiguration<ReportField>
{
    public void Configure(EntityTypeBuilder<ReportField> builder)
    {
        builder.HasKey(u=>u.GUID);
        


        builder.HasIndex(u=>u.ReportGUID);


        builder.HasIndex(u=>u.FieldGUID);


        builder.Property(t => t.ReportGUID).IsRequired();


        builder.Property(t => t.FieldGUID).IsRequired();


        builder.Property(t => t.Gorder).IsRequired();


        builder.Property(t => t.IsActive).IsRequired();


        builder.Property(t => t.Created).IsRequired();


    }
}

