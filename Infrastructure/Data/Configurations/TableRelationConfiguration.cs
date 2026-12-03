
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

public class TableRelationConfiguration : IEntityTypeConfiguration<TableRelation>
{
    public void Configure(EntityTypeBuilder<TableRelation> builder)
    {
        builder.HasKey(u=>u.GUID);
        builder.Property(t=>t.JoinConditionsJson);
        builder.HasQueryFilter(u => !u.IsDelete);


        builder.HasIndex(u=>u.SrcTableGUID);


        builder.HasIndex(u=>u.DestTableGUID);


        builder.HasIndex(u=>u.DeletedBy);


        builder.Property(t => t.SrcTableGUID).IsRequired();


        builder.Property(t => t.DestTableGUID).IsRequired();


        builder.Property(t => t.SrcKey).IsUnicode().HasMaxLength(256).IsRequired();


        builder.Property(t => t.DestKey).IsUnicode().HasMaxLength(256).IsRequired();


        builder.Property(t => t.Deleted);


        builder.Property(t => t.DeletedBy);


        builder.Property(t => t.DeletedByIP).IsUnicode().HasMaxLength(256);


        builder.Property(t => t.IsDelete).IsRequired();


        builder.Property(t => t.LastModified).IsRequired();


        builder.Property(t => t.LastModifiedBy).IsRequired();


        builder.Property(t => t.LastModifiedByIP).IsUnicode().HasMaxLength(256).IsRequired();


        builder.Property(t => t.CreatedBy).IsRequired();


        builder.Property(t => t.CreatedByIP).IsUnicode().HasMaxLength(256).IsRequired();


        builder.Property(t => t.Created).IsRequired();


    }
}

