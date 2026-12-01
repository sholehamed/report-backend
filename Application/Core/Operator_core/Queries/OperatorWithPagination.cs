
using Application.Common.Models;

namespace Application.Core.Operator_core.Queries;

public record OperatorWithPaginationQuery : PageFilter<Operator, OperatorWithPaginationDTO>
{

}

public record OperatorWithPaginationDTO : IMapFrom<Operator>
{

    [PropConfig("عنوان")]
    public string Name { get; init; }

    [PropConfig("کد")]
    public int Gkey { get; init; }

    [PropConfig("کلید")]
    public Guid GUID { get; init; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<Operator, OperatorWithPaginationDTO>();
    }
}

public class
    OperatorWithPaginationQueryHandler : IRequestHandler<OperatorWithPaginationQuery,
    PaginatedList<OperatorWithPaginationDTO>>
{
    private OperatorService OperatorService;
    public OperatorWithPaginationQueryHandler(OperatorService OperatorService)
    {
        this.OperatorService = OperatorService;
    }

    public async Task<PaginatedList<OperatorWithPaginationDTO>> Handle(OperatorWithPaginationQuery request,
        CancellationToken cancellationToken)
    {
        IQueryable<Operator> queryable = OperatorService.Table;
        return await request.ToPaging( queryable,OperatorService.mapper);
    }
}

