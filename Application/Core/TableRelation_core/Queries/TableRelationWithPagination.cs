
using Application.Common.Models;

namespace Application.Core.TableRelation_core.Queries;

public record TableRelationWithPaginationQuery : PageFilter<TableRelation, TableRelationWithPaginationDTO>
{

}

public record TableRelationWithPaginationDTO : IMapFrom<TableRelation>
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
        profile.CreateMap<TableRelation, TableRelationWithPaginationDTO>();
    }
}

public class
    TableRelationWithPaginationQueryHandler : IRequestHandler<TableRelationWithPaginationQuery,
    PaginatedList<TableRelationWithPaginationDTO>>
{
    private TableRelationService TableRelationService;
    public TableRelationWithPaginationQueryHandler(TableRelationService TableRelationService)
    {
        this.TableRelationService = TableRelationService;
    }

    public async Task<PaginatedList<TableRelationWithPaginationDTO>> Handle(TableRelationWithPaginationQuery request,
        CancellationToken cancellationToken)
    {
        IQueryable<TableRelation> queryable = TableRelationService.Table;
        return await request.ToPaging( queryable,TableRelationService.mapper);
    }
}

