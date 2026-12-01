
namespace Application.Core.ReportTable_core.Commands.CreateReportTable;

public record CreateReportTableCommand : IRequest<Guid>, IMapFrom<ReportTable>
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


    public void Mapping(Profile profile)
    {
        profile.CreateMap<CreateReportTableCommand, ReportTable>();
    }
}

public class CreateReportTableCommandHandler : IRequestHandler<CreateReportTableCommand, Guid>
{
    private ReportTableService ReportTableService;
    public CreateReportTableCommandHandler(ReportTableService  ReportTableService)
    {
        this.ReportTableService  = ReportTableService;
    }

    public async Task<Guid> Handle(CreateReportTableCommand request, CancellationToken cancellationToken)
    {
        ReportTable entity = ReportTableService.mapper.Map<ReportTable>(request);

        ReportTableService.Table.Add(entity);

        await ReportTableService.SaveChangesAsync(cancellationToken);

        return entity.GUID;
    }
}


