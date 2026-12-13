using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

public sealed class CustomQuerySourceConfiguration : IEntityTypeConfiguration<CustomQuerySource>
{
    public void Configure(EntityTypeBuilder<CustomQuerySource> builder)
    {
        builder.ToTable("CustomQuerySource");
        builder.HasKey(x => x.GUID);
        builder.Property(x => x.CurrentVersion).IsConcurrencyToken();
        builder.HasIndex(x => new { x.OrganizationGuid, x.OwnerRoleGuid, x.CatalogGuid });
        builder.HasIndex(x => x.CatalogGuid);
        builder.HasOne(x => x.Catalog).WithMany().HasForeignKey(x => x.CatalogGuid).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class CustomQueryRevisionConfiguration : IEntityTypeConfiguration<CustomQueryRevision>
{
    public void Configure(EntityTypeBuilder<CustomQueryRevision> builder)
    {
        builder.ToTable("CustomQueryRevision");
        builder.HasKey(x => x.GUID);
        builder.Property(x => x.DraftJson).IsRequired();
        builder.HasIndex(x => new { x.QueryGuid, x.Version }).IsUnique();
        builder.HasOne(x => x.Query).WithMany(x => x.Revisions).HasForeignKey(x => x.QueryGuid).OnDelete(DeleteBehavior.Restrict);
    }
}
