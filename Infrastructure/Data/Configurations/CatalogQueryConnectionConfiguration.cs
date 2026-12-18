using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

public sealed class CatalogQueryConnectionConfiguration : IEntityTypeConfiguration<CatalogQueryConnection>
{
    public void Configure(EntityTypeBuilder<CatalogQueryConnection> builder)
    {
        builder.ToTable("CatalogQueryConnection");
        builder.HasKey(x=>x.CatalogGuid);
        builder.Property(x=>x.CatalogGuid).ValueGeneratedNever();
        builder.Property(x=>x.DatabaseName).HasMaxLength(256).IsRequired();
        builder.Property(x=>x.Server).HasMaxLength(253).IsRequired();
        builder.Property(x=>x.Username).HasMaxLength(128).IsRequired();
        builder.Property(x=>x.ProtectedPassword).HasMaxLength(2048).IsRequired();
        builder.Property(x=>x.Version).IsConcurrencyToken();
        builder.HasOne<SqlDatabase>().WithOne().HasForeignKey<CatalogQueryConnection>(x=>x.CatalogGuid)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
