using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

public sealed class IndependentReportDesignConfiguration : IEntityTypeConfiguration<IndependentReportDesign>
{
    public void Configure(EntityTypeBuilder<IndependentReportDesign> builder)
    {
        builder.ToTable("IndependentReportDesign");
        builder.HasKey(x=>x.GUID);
        builder.Property(x=>x.Name).IsRequired().HasMaxLength(256).IsUnicode();
        builder.Property(x=>x.IdentityJson).IsRequired();
        builder.Property(x=>x.ParameterJson).IsRequired();
        builder.Property(x=>x.SchemaJson).IsRequired();
        builder.HasIndex(x=>new{x.OrganizationGuid,x.OwnerRoleGuid});
        builder.HasOne<SqlDatabase>().WithMany().HasForeignKey(x=>x.CatalogGuid).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class IndependentReportDatasetConfiguration : IEntityTypeConfiguration<IndependentReportDataset>
{
    public void Configure(EntityTypeBuilder<IndependentReportDataset> builder)
    {
        builder.ToTable("IndependentReportDataset",table=>
        {
            table.HasCheckConstraint("CK_IndependentReportDataset_Source",
                "(\"QueryDesignGuid\" IS NOT NULL AND \"ComposedDesignGuid\" IS NULL) OR (\"QueryDesignGuid\" IS NULL AND \"ComposedDesignGuid\" IS NOT NULL)");
            table.HasCheckConstraint("CK_IndependentReportDataset_Position","\"Position\" >= 0 AND \"Position\" < 8");
        });
        builder.HasKey(x=>x.GUID);
        builder.HasIndex(x=>new{x.ReportDesignGuid,x.DatasetGuid}).IsUnique();
        builder.HasIndex(x=>new{x.ReportDesignGuid,x.Position}).IsUnique();
        builder.HasOne<IndependentReportDesign>().WithMany().HasForeignKey(x=>x.ReportDesignGuid).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<QueryReportDesign>().WithMany().HasForeignKey(x=>x.QueryDesignGuid).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ComposedReportDesign>().WithMany().HasForeignKey(x=>x.ComposedDesignGuid).OnDelete(DeleteBehavior.Restrict);
    }
}
