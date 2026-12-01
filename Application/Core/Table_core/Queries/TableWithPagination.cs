
using Application.Common.Models;

namespace Application.Core.Table_core.Queries;

public record TableWithPaginationQuery : PageFilter<Table, TableWithPaginationDTO>
{
    public Guid SqlDatabaseGUID { get; set; }

}

public record TableWithPaginationDTO : IMapFrom<Table>
{

    [PropConfig("دیتا بیس")]
    public string SqlDatabaseFaName { get; init; }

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
    [PropConfig("دسته بندی")]
    public string? Category { get; set; }

    public void Mapping(Profile profile)
    {
        profile.CreateMap<Table, TableWithPaginationDTO>()
            .ForMember(x=>x.SqlDatabaseFaName,opt=>opt.MapFrom(x=>x.SqlDatabase.FaName))
            .ForMember(x=>x.Category,opt=>opt.MapFrom(x=>x.Category.Title))
;
    }
}

public class
    TableWithPaginationQueryHandler : IRequestHandler<TableWithPaginationQuery,
    PaginatedList<TableWithPaginationDTO>>
{
    private TableService TableService;
    public TableWithPaginationQueryHandler(TableService TableService)
    {
        this.TableService = TableService;
    }

    public async Task<PaginatedList<TableWithPaginationDTO>> Handle(TableWithPaginationQuery request,
        CancellationToken cancellationToken)
    {
        IQueryable<Table> queryable = TableService.Table.Where(x=>x.SqlDatabaseGUID==request.SqlDatabaseGUID);
        return await request.ToPaging( queryable,TableService.mapper);
    }
}

