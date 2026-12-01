
namespace Application.Core.ReportTable_core.Commands.UpdateReportTable;

public record UpdateReportTableCommand : IRequest, IMapFrom<ReportTable>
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
        profile.CreateMap<UpdateReportTableCommand, ReportTable>();
    }
}

public class UpdateReportTableCommandHandler : IRequestHandler<UpdateReportTableCommand>
{
    private ReportTableService ReportTableService;

    public UpdateReportTableCommandHandler(ReportTableService ReportTableService)
    {
        this.ReportTableService = ReportTableService;
    }

    public async Task Handle(UpdateReportTableCommand request, CancellationToken cancellationToken)
    {
        ReportTable? OldEntity = await ReportTableService.Table
            .FindAsync(request.GUID, cancellationToken);

        Guard.Against.NotFound(request.GUID, OldEntity);
        
        ReportTableService.mapper.Map(request, OldEntity);
        
        await ReportTableService.SaveChangesAsync(cancellationToken);
    }
}

