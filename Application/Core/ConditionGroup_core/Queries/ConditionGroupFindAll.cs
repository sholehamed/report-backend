

namespace Application.Core.ConditionGroup_core.Queries;

public record ConditionGroupFindAllQuery : IRequest<List<ConditionGroupFindAllDTO>>
{

}

public record ConditionGroupFindAllDTO : IMapFrom<ConditionGroup>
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
        profile.CreateMap<ConditionGroup, ConditionGroupFindAllDTO>();
    }
}

public class
    ConditionGroupFindAllQueryHandler : IRequestHandler<ConditionGroupFindAllQuery,
    List<ConditionGroupFindAllDTO>>
{
    private ConditionGroupService ConditionGroupService;
    public ConditionGroupFindAllQueryHandler(ConditionGroupService ConditionGroupService)
    {
        this.ConditionGroupService = ConditionGroupService;
    }

    public async Task<List<ConditionGroupFindAllDTO>> Handle(ConditionGroupFindAllQuery request,
        CancellationToken cancellationToken)
    {
        
        return await ConditionGroupService.Table.AsNoTracking()
            .ProjectTo<ConditionGroupFindAllDTO>(ConditionGroupService.mapper.ConfigurationProvider).ToListAsync();
    }
}



