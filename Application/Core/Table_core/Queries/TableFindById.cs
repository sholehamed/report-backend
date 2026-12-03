
namespace Application.Core.Table_core.Queries;

public record TableFindByIdQuery(Guid GUID) : IRequest<TableFindByIdDTO>;

public record TableFindByIdDTO : IMapFrom<Table>
{
    
    [PropConfig("دیتا بیس")]
    public Guid SqlDatabaseGUID { get; init; }
    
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
    public Guid CategoryGUID { get; set; }


    public bool? EnableSoftDeleteFilter { get; set; }
    public string? SoftDeleteColumn { get; set; }
    public bool? EnableOrgLocationFilter { get; set; }
    public string? OrgLocationColumn { get; set; }

    public void Mapping(Profile profile)
    {
        profile.CreateMap<Table, TableFindByIdDTO>();
    }
}

public class
    TableFindByIdQueryHandler : IRequestHandler<TableFindByIdQuery, TableFindByIdDTO>
{
    private TableService TableService;

    public TableFindByIdQueryHandler(TableService TableService)
    {
        this.TableService = TableService;
    }

    public async Task<TableFindByIdDTO> Handle(TableFindByIdQuery request,
        CancellationToken cancellationToken)
    {
        TableFindByIdDTO? Data = TableService.Table.AsNoTracking().Where(a=>a.GUID==request.GUID)
            .ProjectTo<TableFindByIdDTO>(TableService.mapper.ConfigurationProvider).FirstOrDefault();
        Guard.Against.NotFound(request.GUID, Data);
        return Data;
    }
}

