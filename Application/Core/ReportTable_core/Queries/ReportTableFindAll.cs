

namespace Application.Core.ReportTable_core.Queries;

public record ReportTableFindAllQuery : IRequest<List<ReportTableFindAllDTO>>
{

}

public record ReportTableFindAllDTO : IMapFrom<ReportTable>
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
        profile.CreateMap<ReportTable, ReportTableFindAllDTO>();
    }
}

public class
    ReportTableFindAllQueryHandler : IRequestHandler<ReportTableFindAllQuery,
    List<ReportTableFindAllDTO>>
{
    private ReportTableService ReportTableService;
    public ReportTableFindAllQueryHandler(ReportTableService ReportTableService)
    {
        this.ReportTableService = ReportTableService;
    }

    public async Task<List<ReportTableFindAllDTO>> Handle(ReportTableFindAllQuery request,
        CancellationToken cancellationToken)
    {
        
        return await ReportTableService.Table.AsNoTracking()
            .ProjectTo<ReportTableFindAllDTO>(ReportTableService.mapper.ConfigurationProvider).ToListAsync();
    }
}



