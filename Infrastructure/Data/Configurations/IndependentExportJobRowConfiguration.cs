using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

public sealed class IndependentExportJobRowConfiguration : IEntityTypeConfiguration<IndependentExportJobRow>
{
    public void Configure(EntityTypeBuilder<IndependentExportJobRow> builder)
    {
        builder.ToTable("IndependentExportJob",table=>{
            table.HasCheckConstraint("CK_IndependentExportJob_State",
                "\"Status\" IN ('Queued','Running','Succeeded','Failed','Cancelled','Expired') AND \"Revision\">=1 AND \"Attempts\" BETWEEN 0 AND 10");
            table.HasCheckConstraint("CK_IndependentExportJob_Lease",
                "((\"Status\"='Running' AND \"Lease\" IS NOT NULL AND \"LeaseUntilUtcTicks\" IS NOT NULL AND \"LeaseUntilUtcTicks\">\"UpdatedUtcTicks\" AND \"Attempts\">=1) OR (\"Status\"<>'Running' AND \"Lease\" IS NULL AND \"LeaseUntilUtcTicks\" IS NULL))");
            table.HasCheckConstraint("CK_IndependentExportJob_Artifact",
                "((\"Status\"='Succeeded' AND \"ArtifactLength\" IS NOT NULL AND \"ArtifactLength\">0 AND \"ArtifactSha256\" IS NOT NULL) OR (\"Status\"<>'Succeeded' AND \"ArtifactLength\" IS NULL AND \"ArtifactSha256\" IS NULL))");
            table.HasCheckConstraint("CK_IndependentExportJob_Clock",
                "\"CreatedUtcTicks\">=0 AND \"UpdatedUtcTicks\">=\"CreatedUtcTicks\" AND \"UpdatedUtcTicks\"<=3155378975999999999");
            table.HasCheckConstraint("CK_IndependentExportJob_Format","\"Format\" IN ('csv','xlsx','pdf')");
        });
        builder.HasKey(x=>x.GUID);
        builder.Property(x=>x.GUID).ValueGeneratedNever();
        builder.Property(x=>x.Revision).IsConcurrencyToken();
        builder.Property(x=>x.DefinitionStamp).HasMaxLength(64).IsRequired();
        builder.Property(x=>x.Format).HasMaxLength(4).IsRequired();
        builder.Property(x=>x.InputsJson).IsRequired();
        builder.Property(x=>x.Fingerprint).HasMaxLength(64).IsRequired();
        builder.Property(x=>x.Status).HasMaxLength(16).IsRequired();
        builder.Property(x=>x.ArtifactSha256).HasMaxLength(64);
        builder.HasIndex(x=>new{x.UserGuid,x.RoleGuid,x.OrganizationGuid,x.IdempotencyKey}).IsUnique()
            .HasDatabaseName("UX_IndependentExportJob_OwnerKey");
        builder.HasIndex(x=>new{x.Status,x.CreatedUtcTicks,x.GUID}).HasDatabaseName("IX_IndependentExportJob_Queue");
        builder.HasIndex(x=>new{x.Status,x.LeaseUntilUtcTicks}).HasDatabaseName("IX_IndependentExportJob_Lease");
        builder.HasIndex(x=>new{x.Status,x.UpdatedUtcTicks}).HasDatabaseName("IX_IndependentExportJob_Retention");
        builder.HasIndex(x=>new{x.UserGuid,x.RoleGuid,x.OrganizationGuid,x.ReportGuid,x.CreatedUtcTicks,x.GUID})
            .HasDatabaseName("IX_IndependentExportJob_OwnerReportHistory");
        // No FK to mutable report metadata: stale/deleted definitions must be
        // denied by the executor without blocking legacy report deletion.
    }
}
