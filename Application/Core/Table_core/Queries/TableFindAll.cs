using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;


namespace Application.Core.Table_core.Queries;

public record TableFindAllQuery(Guid SqlDatabaseGUID, bool ForDesigner = false) : IRequest<List<TableFindAllDTO>>
{

}

public record TableFindAllDTO : IMapFrom<Table>
{

    [PropConfig("دیتا بیس")]
    public Guid SqlDatabaseGUID { get; init; }

    [PropConfig("گروه جدول")]
    public Guid CategoryGUID { get; init; }

    [PropConfig("عنوان فارسی")]
    public string Name { get; init; }

    [PropConfig("عنوان اصلی")]
    public string EnName { get; init; }

    [PropConfig("عنوان کلید")]
    public string KeyName { get; init; }

    [PropConfig("اسکیما")]
    public string Schema { get; init; }

    [PropConfig("کلید")]
    public Guid GUID { get; init; }



    public void Mapping(Profile profile)
    {
        profile.CreateMap<Table, TableFindAllDTO>();
    }
}

public class
    TableFindAllQueryHandler : IRequestHandler<TableFindAllQuery,
    List<TableFindAllDTO>>
{
    private TableService TableService;
    private readonly Application.Core.Permission_core.ReportFieldPolicy policy;
    private readonly ILogger<TableFindAllQueryHandler> logger;
    private readonly IHostEnvironment environment;
    public TableFindAllQueryHandler(TableService TableService, Application.Core.Permission_core.ReportFieldPolicy policy, ILogger<TableFindAllQueryHandler> logger, IHostEnvironment environment)
    {
        this.TableService = TableService;
        this.policy = policy;
        this.logger = logger;
        this.environment = environment;
    }

    public async Task<List<TableFindAllDTO>> Handle(TableFindAllQuery request,
        CancellationToken cancellationToken)
    {
        
        var sources = TableService.Table.AsNoTracking().Where(x=>x.SqlDatabaseGUID==request.SqlDatabaseGUID);
        Guid? role = null;
        if (request.ForDesigner)
        {
            role = policy.Role;
            var allowed = policy.AllowedFields(role);
            sources = sources.Where(t=>allowed.Any(f=>f.TableGUID==t.GUID));
        }
        // Materialize the fully filtered source query before mapping. Keep the role
        // and catalog predicates in SQL; avoid AutoMapper's IQueryable projection.
        var rows = await sources.ToListAsync(cancellationToken);
        var result = rows.Select(t => new TableFindAllDTO
        {
            GUID = t.GUID,
            SqlDatabaseGUID = t.SqlDatabaseGUID,
            CategoryGUID = t.CategoryGUID,
            Name = t.Name,
            EnName = t.EnName,
            KeyName = t.KeyName,
            Schema = t.Schema
        }).ToList();
        if (request.ForDesigner && environment.IsDevelopment())
            logger.LogInformation("DesignerSources: RoleGUID={RoleGuid}, SqlDatabaseGUID={CatalogGuid}, SourceCount={SourceCount}",
                role, request.SqlDatabaseGUID, result.Count);
        return result;
    }
}



