using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

public sealed class QueryReportDesignConfiguration : IEntityTypeConfiguration<QueryReportDesign>
{
    public void Configure(EntityTypeBuilder<QueryReportDesign> builder)
    {
        builder.ToTable("QueryReportDesign");
        builder.HasKey(x=>x.GUID);
        builder.Property(x=>x.Name).IsRequired().HasMaxLength(256).IsUnicode();
        builder.Property(x=>x.SchemaJson).IsRequired();
        builder.Property(x=>x.SelectedOrdinalsJson).IsRequired();
        builder.HasIndex(x=>x.RevisionGuid);
        builder.HasOne(x=>x.Revision).WithMany().HasForeignKey(x=>x.RevisionGuid).OnDelete(DeleteBehavior.Restrict);
    }
}
