
namespace Application.Core.ConditionGroup_core.Queries;

public record ConditionGroupFindByIdQuery(Guid GUID) : IRequest<ConditionGroupFindByIdDTO>;

public record ConditionGroupFindByIdDTO : IMapFrom<ConditionGroup>
{
    
    [PropConfig("گزارش")]
    public Guid ReportGUID { get; init; }
    
    [PropConfig("گروه پدر")]
    public Guid? PConditionGroupGUID { get; init; }
    
    [PropConfig("نوع ترکیب شرط")]
    public int ConditionCombinationType { get; init; }
    
    [PropConfig("کلید")]
    public Guid GUID { get; init; }



    public void Mapping(Profile profile)
    {
        profile.CreateMap<ConditionGroup, ConditionGroupFindByIdDTO>();
    }
}

public class
    ConditionGroupFindByIdQueryHandler : IRequestHandler<ConditionGroupFindByIdQuery, ConditionGroupFindByIdDTO>
{
    private ConditionGroupService ConditionGroupService;

    public ConditionGroupFindByIdQueryHandler(ConditionGroupService ConditionGroupService)
    {
        this.ConditionGroupService = ConditionGroupService;
    }

    public async Task<ConditionGroupFindByIdDTO> Handle(ConditionGroupFindByIdQuery request,
        CancellationToken cancellationToken)
    {
        ConditionGroupFindByIdDTO? Data = ConditionGroupService.Table.AsNoTracking().Where(a=>a.GUID==request.GUID)
            .ProjectTo<ConditionGroupFindByIdDTO>(ConditionGroupService.mapper.ConfigurationProvider).FirstOrDefault();
        Guard.Against.NotFound(request.GUID, Data);
        return Data;
    }
}

