using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

public sealed class ComposedReportDesignConfiguration : IEntityTypeConfiguration<ComposedReportDesign>
{
    public void Configure(EntityTypeBuilder<ComposedReportDesign> builder)
    {
        builder.ToTable("ComposedReportDesign");
        builder.HasKey(x=>x.GUID);
        builder.Property(x=>x.Name).IsRequired().HasMaxLength(256).IsUnicode();
        builder.Property(x=>x.DefinitionJson).IsRequired();
        builder.Property(x=>x.SchemaJson).IsRequired();
        builder.HasIndex(x=>new{x.OrganizationGuid,x.OwnerRoleGuid});
        builder.HasOne<Table>().WithMany().HasForeignKey(x=>x.LeftTableGuid).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Table>().WithMany().HasForeignKey(x=>x.RightTableGuid).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CustomQueryRevision>().WithMany().HasForeignKey(x=>x.LeftRevisionGuid).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CustomQueryRevision>().WithMany().HasForeignKey(x=>x.RightRevisionGuid).OnDelete(DeleteBehavior.Restrict);
    }
}
