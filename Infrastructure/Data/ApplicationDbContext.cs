using System.Reflection;
using Application.Common.Interfaces;
using Application.Common.Utility.Security;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Data;

public class ApplicationDbContext : DbContext, IApplicationDbContext
{
    private IApplicationDbContext _applicationDbContextImplementation;
    private AuthService AuthService;

    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options, AuthService AuthService) : base(options)
    {
        this.AuthService = AuthService;
    }


   
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());
        foreach (var entityType in builder.Model.GetEntityTypes())
        {
            foreach (var foreignKey in entityType.GetForeignKeys())
            {
                foreignKey.DeleteBehavior = DeleteBehavior.Restrict; 
            }
        }
    }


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
    public DbSet<IndependentExportJobRow> IndependentExportJob { get; set; }
}