using Application.Core.TableRelation_core.Queries;

namespace Application.Core.ReportTable_core.Commands.ReportTableInsertRelations;

public record ReportTableInsertRelationsCommand : IRequest<Guid>, IMapFrom<ReportTable>
{
    [PropConfig("کد مسیر")] public string Hash { get; set; }
    [PropConfig("کد گزارش")] public Guid ReportGUID { get; set; }

    [PropConfig("کد جدول")] public Guid TargetTableGUID { get; set; }

    public void Mapping(Profile profile)
    {
        profile.CreateMap<ReportTableInsertRelationsCommand, ReportTable>();
    }
}

public class ReportTableInsertRelationsCommandHandler : IRequestHandler<ReportTableInsertRelationsCommand, Guid>
{
    private TableRelationService TableRelationService;
    private ReportTableService ReportTableService;

    private ReportFieldService ReportFieldService;
    private readonly Application.Core.Permission_core.ReportFieldPolicy policy;

    public ReportTableInsertRelationsCommandHandler(TableRelationService tableRelationService, ReportTableService reportTableService, ReportFieldService reportFieldService, Application.Core.Permission_core.ReportFieldPolicy policy)
    {
        TableRelationService = tableRelationService;
        ReportTableService = reportTableService;
        ReportFieldService = reportFieldService;
        this.policy = policy;
    }

    public async Task<Guid> Handle(ReportTableInsertRelationsCommand request, CancellationToken cancellationToken)
    {
        await policy.RequireSource(request.TargetTableGUID,cancellationToken);
        List<TableRelationGetRelationsDTO> relationDatas =
            await TableRelationService.GetNewReportTables(request.ReportGUID, request.TargetTableGUID);

        TableRelationGetRelationsDTO dto = relationDatas.First(a => a.Hash == request.Hash);

        List<ReportTable> reportTables = dto.ReportTables;
        
        ReportTableService.db.ReportTable.AddRange(reportTables);

        await ReportTableService.SaveChangesAsync(cancellationToken);

        await ReportFieldService.AutoInsertFields(request.ReportGUID);
        
        return Guid.Empty;
    }
}