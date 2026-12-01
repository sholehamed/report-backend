
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

public class ConditionGroupConfiguration : IEntityTypeConfiguration<ConditionGroup>
{
    public void Configure(EntityTypeBuilder<ConditionGroup> builder)
    {
        builder.HasKey(u=>u.GUID);
        


        builder.HasIndex(u=>u.ReportGUID);


        builder.HasIndex(u=>u.PConditionGroupGUID);


        builder.HasIndex(u=>u.Path).IsUnique();


        builder.HasIndex(u=>u.Level);


        builder.HasIndex(u=>u.Gkey).IsUnique();


        builder.Property(t => t.ReportGUID).IsRequired();


        builder.Property(t => t.PConditionGroupGUID);


        builder.Property(t => t.Path).IsUnicode().HasMaxLength(128).IsRequired();


        builder.Property(t => t.Level).IsRequired();


        builder.Property(t => t.Gkey).IsRequired();


        builder.Property(t => t.Created).IsRequired();


    }
}

