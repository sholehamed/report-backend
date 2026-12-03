
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

public class ReportTableConfiguration : IEntityTypeConfiguration<ReportTable>
{
    public void Configure(EntityTypeBuilder<ReportTable> builder)
    {
        builder.HasKey(u=>u.GUID);
        builder.Property(t=>t.JoinConditionsJson);
        


        builder.HasIndex(u=>u.ReportGUID);


        builder.HasIndex(u=>u.TableRelationGUID);


        builder.HasIndex(u=>u.ChildTableGUID);


        builder.HasIndex(u=>u.ParentTableGUID);


        builder.Property(t => t.ReportGUID).IsRequired();


        builder.Property(t => t.ChildColumnName).IsUnicode().HasMaxLength(256).IsRequired();


        builder.Property(t => t.ParentColumnName).IsUnicode().HasMaxLength(256).IsRequired();


        builder.Property(t => t.ChildTableAlias).IsUnicode().HasMaxLength(256).IsRequired();


        builder.Property(t => t.ParentTableAlias).IsUnicode().HasMaxLength(256).IsRequired();


        builder.Property(t => t.Level).IsRequired();


        builder.Property(t => t.TableRelationGUID);


        builder.Property(t => t.ChildTableGUID);


        builder.Property(t => t.ParentTableGUID);


        builder.Property(t => t.PathIdentifier);


        builder.Property(t => t.Created).IsRequired();


    }
}

