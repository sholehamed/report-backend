

namespace Application.Core.Table_core.Queries;

public record TableCmbQuery(Guid SqlDatabaseGUID) : IRequest<List<TableCmbDTO>>
{

}

public record TableCmbDTO : IMapFrom<Table>
{

     [PropConfig("عنوان")]
    public string Title { get; init; }

    [PropConfig("کلید")]
    public Guid GUID { get; init; }



    public void Mapping(Profile profile)
    {
        profile.CreateMap<Table, TableCmbDTO>().ForMember(x=>x.Title,opt=>opt.MapFrom(x=>x.Name));
    }
}

public class
    TableCmbQueryHandler : IRequestHandler<TableCmbQuery,
    List<TableCmbDTO>>
{
    private TableService TableService;
    public TableCmbQueryHandler(TableService TableService)
    {
        this.TableService = TableService;
    }

    public async Task<List<TableCmbDTO>> Handle(TableCmbQuery request,
        CancellationToken cancellationToken)
    {
        
        return await TableService.Table.AsNoTracking().Where(x=>x.SqlDatabaseGUID==request.SqlDatabaseGUID)
            .ProjectTo<TableCmbDTO>(TableService.mapper.ConfigurationProvider).ToListAsync();
    }
}



