
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

public class TableConfiguration : IEntityTypeConfiguration<Table>
{
    public void Configure(EntityTypeBuilder<Table> builder)
    {
        builder.HasKey(u=>u.GUID);
        builder.HasQueryFilter(u => !u.IsDelete);


        builder.HasIndex(u=>u.SqlDatabaseGUID);


        builder.HasIndex(u=>u.DeletedBy);


        builder.Property(t => t.SqlDatabaseGUID).IsRequired();


        builder.Property(t => t.Name).IsUnicode().HasMaxLength(256).IsRequired();


        builder.Property(t => t.EnName).IsUnicode().HasMaxLength(256).IsRequired();


        builder.Property(t => t.KeyName).IsUnicode().HasMaxLength(256).IsRequired();


        builder.Property(t => t.Schema).IsUnicode().HasMaxLength(256).IsRequired();


        builder.Property(t => t.SoftDeleteColumn).HasMaxLength(128);
        builder.Property(t => t.OrgLocationColumn).HasMaxLength(128);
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

