
using Application.Common.Models;

namespace Application.Core.ConditionGroup_core.Queries;

public record ConditionGroupWithPaginationQuery : PageFilter<ConditionGroup, ConditionGroupWithPaginationDTO>
{

}

public record ConditionGroupWithPaginationDTO : IMapFrom<ConditionGroup>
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
        profile.CreateMap<ConditionGroup, ConditionGroupWithPaginationDTO>();
    }
}

public class
    ConditionGroupWithPaginationQueryHandler : IRequestHandler<ConditionGroupWithPaginationQuery,
    PaginatedList<ConditionGroupWithPaginationDTO>>
{
    private ConditionGroupService ConditionGroupService;
    public ConditionGroupWithPaginationQueryHandler(ConditionGroupService ConditionGroupService)
    {
        this.ConditionGroupService = ConditionGroupService;
    }

    public async Task<PaginatedList<ConditionGroupWithPaginationDTO>> Handle(ConditionGroupWithPaginationQuery request,
        CancellationToken cancellationToken)
    {
        IQueryable<ConditionGroup> queryable = ConditionGroupService.Table;
        return await request.ToPaging( queryable,ConditionGroupService.mapper);
    }
}

