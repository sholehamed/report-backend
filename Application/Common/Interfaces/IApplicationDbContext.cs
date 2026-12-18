
namespace Application.Common.Interfaces;
public interface IApplicationDbContext
{
    public DbSet<ConditionGroup> ConditionGroup { get; set; }
    public DbSet<Field> Field { get; set; }
    public DbSet<Operator> Operator { get; set; }
    public DbSet<Report> Report { get; set; }
    public DbSet<ReportCategory> ReportCategory { get; set; }
    public DbSet<Permission> Permission { get; set; }
    public DbSet<ReportField> ReportField { get; set; }
    public DbSet<ReportTable> ReportTable { get; set; }
    public DbSet<SqlDatabase> SqlDatabase { get; set; }
    public DbSet<Table> Table { get; set; }
    public DbSet<TableRelation> TableRelation { get; set; }
    public DbSet<CatalogQueryConnection> CatalogQueryConnection { get; set; }
    public DbSet<CustomQuerySource> CustomQuerySource { get; set; }
    public DbSet<CustomQueryRevision> CustomQueryRevision { get; set; }
    public DbSet<QueryReportDesign> QueryReportDesign { get; set; }
    public DbSet<ComposedReportDesign> ComposedReportDesign { get; set; }
    public DbSet<ReportParameterProfile> ReportParameterProfile { get; set; }
    public DbSet<IndependentReportDesign> IndependentReportDesign { get; set; }
    public DbSet<IndependentReportDataset> IndependentReportDataset { get; set; }
    public DbSet<IndependentReportLayout> IndependentReportLayout { get; set; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}

