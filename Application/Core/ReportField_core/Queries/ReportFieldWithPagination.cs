
using Application.Common.Models;

namespace Application.Core.ReportField_core.Queries;

public record ReportFieldWithPaginationQuery : PageFilter<ReportField, ReportFieldWithPaginationDTO>
{

}

public record ReportFieldWithPaginationDTO : IMapFrom<ReportField>
{

    [PropConfig("گزارش")]
    public Guid ReportGUID { get; init; }

    [PropConfig("گزارش")]
    public Guid? ReportTableGUID { get; init; }

    [PropConfig("فیلد")]
    public Guid FieldGUID { get; init; }

    [PropConfig("ترتیب نمایش")]
    public int Gorder { get; init; }

    [PropConfig("نمایش در گزارش")]
    public bool IsActive { get; init; }

    [PropConfig("کلید")]
    public Guid GUID { get; init; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<ReportField, ReportFieldWithPaginationDTO>();
    }
}

public class
    ReportFieldWithPaginationQueryHandler : IRequestHandler<ReportFieldWithPaginationQuery,
    PaginatedList<ReportFieldWithPaginationDTO>>
{
    private ReportFieldService ReportFieldService;
    public ReportFieldWithPaginationQueryHandler(ReportFieldService ReportFieldService)
    {
        this.ReportFieldService = ReportFieldService;
    }

    public async Task<PaginatedList<ReportFieldWithPaginationDTO>> Handle(ReportFieldWithPaginationQuery request,
        CancellationToken cancellationToken)
    {
        IQueryable<ReportField> queryable = ReportFieldService.Table;
        return await request.ToPaging( queryable,ReportFieldService.mapper);
    }
}

