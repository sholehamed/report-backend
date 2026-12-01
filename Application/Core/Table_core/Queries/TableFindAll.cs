

namespace Application.Core.Table_core.Queries;

public record TableFindAllQuery(Guid SqlDatabaseGUID) : IRequest<List<TableFindAllDTO>>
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
    public TableFindAllQueryHandler(TableService TableService)
    {
        this.TableService = TableService;
    }

    public async Task<List<TableFindAllDTO>> Handle(TableFindAllQuery request,
        CancellationToken cancellationToken)
    {
        
        return await TableService.Table.AsNoTracking().Where(x=>x.SqlDatabaseGUID== request.SqlDatabaseGUID)
            .ProjectTo<TableFindAllDTO>(TableService.mapper.ConfigurationProvider).ToListAsync();
    }
}



