
namespace Application.Core.ReportTable_core.Queries;

public record ReportTableFindByIdQuery(Guid GUID) : IRequest<ReportTableFindByIdDTO>;

public record ReportTableFindByIdDTO : IMapFrom<ReportTable>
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
        profile.CreateMap<ReportTable, ReportTableFindByIdDTO>();
    }
}

public class
    ReportTableFindByIdQueryHandler : IRequestHandler<ReportTableFindByIdQuery, ReportTableFindByIdDTO>
{
    private ReportTableService ReportTableService;

    public ReportTableFindByIdQueryHandler(ReportTableService ReportTableService)
    {
        this.ReportTableService = ReportTableService;
    }

    public async Task<ReportTableFindByIdDTO> Handle(ReportTableFindByIdQuery request,
        CancellationToken cancellationToken)
    {
        ReportTableFindByIdDTO? Data = ReportTableService.Table.AsNoTracking().Where(a=>a.GUID==request.GUID)
            .ProjectTo<ReportTableFindByIdDTO>(ReportTableService.mapper.ConfigurationProvider).FirstOrDefault();
        Guard.Against.NotFound(request.GUID, Data);
        return Data;
    }
}

