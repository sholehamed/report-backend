using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

public sealed class ReportParameterProfileConfiguration : IEntityTypeConfiguration<ReportParameterProfile>
{
    public void Configure(EntityTypeBuilder<ReportParameterProfile> builder)
    {
        builder.ToTable("ReportParameterProfile",table=>table.HasCheckConstraint("CK_ReportParameterProfile_Parent",
            "(\"QueryDesignGuid\" IS NOT NULL AND \"ComposedDesignGuid\" IS NULL) OR (\"QueryDesignGuid\" IS NULL AND \"ComposedDesignGuid\" IS NOT NULL)"));
        builder.HasKey(x=>x.GUID);
        builder.Property(x=>x.Name).IsRequired().HasMaxLength(256).IsUnicode();
        builder.Property(x=>x.DocumentJson).IsRequired();
        builder.HasIndex(x=>new{x.OrganizationGuid,x.OwnerRoleGuid});
        builder.HasOne<QueryReportDesign>().WithMany().HasForeignKey(x=>x.QueryDesignGuid).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ComposedReportDesign>().WithMany().HasForeignKey(x=>x.ComposedDesignGuid).OnDelete(DeleteBehavior.Restrict);
    }
}
