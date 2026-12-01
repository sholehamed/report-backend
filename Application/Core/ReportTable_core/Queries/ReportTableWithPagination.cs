
using Application.Common.Models;

namespace Application.Core.ReportTable_core.Queries;

public record ReportTableWithPaginationQuery : PageFilter<ReportTable, ReportTableWithPaginationDTO>
{

}

public record ReportTableWithPaginationDTO : IMapFrom<ReportTable>
{

    [PropConfig("گزارش")]
    public Guid ReportGUID { get; init; }

    [PropConfig("ستون در جدول فرزند")]
    public string ChildColumnName { get; init; }

    [PropConfig("ستون در جدول پدر")]
    public string ParentColumnName { get; init; }

    [PropConfig("نام جدول فرزند در کوری")]
    public string ChildTableAlias { get; init; }

    [PropConfig("نام جدول پدر در کوری")]
    public string ParentTableAlias { get; init; }

    [PropConfig("Level")]
    public int Level { get; init; }

    [PropConfig("گزارش")]
    public Guid? TableRelationGUID { get; init; }

    [PropConfig("جدول فرزند")]
    public Guid? ChildTableGUID { get; init; }

    [PropConfig("جدول پدر")]
    public Guid? ParentTableGUID { get; init; }

    [PropConfig("کلید")]
    public Guid GUID { get; init; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<ReportTable, ReportTableWithPaginationDTO>();
    }
}

public class
    ReportTableWithPaginationQueryHandler : IRequestHandler<ReportTableWithPaginationQuery,
    PaginatedList<ReportTableWithPaginationDTO>>
{
    private ReportTableService ReportTableService;
    public ReportTableWithPaginationQueryHandler(ReportTableService ReportTableService)
    {
        this.ReportTableService = ReportTableService;
    }

    public async Task<PaginatedList<ReportTableWithPaginationDTO>> Handle(ReportTableWithPaginationQuery request,
        CancellationToken cancellationToken)
    {
        IQueryable<ReportTable> queryable = ReportTableService.Table;
        return await request.ToPaging( queryable,ReportTableService.mapper);
    }
}

