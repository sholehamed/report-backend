
namespace Application.Core.TableRelation_core.Queries;

public record TableRelationFindByIdQuery(Guid GUID) : IRequest<TableRelationFindByIdDTO>;

public record TableRelationFindByIdDTO : IMapFrom<TableRelation>
{
    
    [PropConfig("جدول مبدا")]
    public Guid SrcTableGUID { get; init; }
    
    [PropConfig("جدول پدر")]
    public Guid DestTableGUID { get; init; }
    
    [PropConfig("عنوان ستون مبدا")]
    public string SrcKey { get; init; }
    
    [PropConfig("عنوان ستون مقصد")]
    public string DestKey { get; init; }
    
    [PropConfig("کلید")]
    public Guid GUID { get; init; }



    public void Mapping(Profile profile)
    {
        profile.CreateMap<TableRelation, TableRelationFindByIdDTO>();
    }
}

public class
    TableRelationFindByIdQueryHandler : IRequestHandler<TableRelationFindByIdQuery, TableRelationFindByIdDTO>
{
    private TableRelationService TableRelationService;

    public TableRelationFindByIdQueryHandler(TableRelationService TableRelationService)
    {
        this.TableRelationService = TableRelationService;
    }

    public async Task<TableRelationFindByIdDTO> Handle(TableRelationFindByIdQuery request,
        CancellationToken cancellationToken)
    {
        TableRelationFindByIdDTO? Data = TableRelationService.Table.AsNoTracking().Where(a=>a.GUID==request.GUID)
            .ProjectTo<TableRelationFindByIdDTO>(TableRelationService.mapper.ConfigurationProvider).FirstOrDefault();
        Guard.Against.NotFound(request.GUID, Data);
        return Data;
    }
}

