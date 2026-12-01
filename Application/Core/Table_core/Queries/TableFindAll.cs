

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
    public TableFindAllQueryHandler(TableService TableService, Application.Core.Permission_core.ReportFieldPolicy policy)
    {
        this.TableService = TableService;
        this.policy = policy;
    }

    public async Task<List<TableFindAllDTO>> Handle(TableFindAllQuery request,
        CancellationToken cancellationToken)
    {
        
        var sources = TableService.Table.AsNoTracking().Where(x=>x.SqlDatabaseGUID==request.SqlDatabaseGUID);
        if(request.ForDesigner){var allowed=policy.AllowedFields(policy.Role);sources=sources.Where(t=>allowed.Any(f=>f.TableGUID==t.GUID));}
        return await sources
            .ProjectTo<TableFindAllDTO>(TableService.mapper.ConfigurationProvider).ToListAsync();
    }
}



