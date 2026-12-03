using Newtonsoft.Json;

namespace Application.Core.TableRelation_core.Queries;

public record TableRelationGetRelationsQuery(Guid ReportGUID, Guid TargetTableGUID)
    : IRequest<List<TableRelationGetRelationsDTO>>
{
}

public record TableRelationGetRelationsDTO : IMapFrom<TableRelation>
{
    [PropConfig("کد مسیر")] public string Hash { get; set; }
    [PropConfig("توضیحات مسیر")] public string Path { get; set; }
    public string? DisplayPath { get; set; }
    [PropConfig("تعداد مسیر")] public int Level { get; set; }
    [PropConfig("کد شروع مسیر")] public Guid Start { get; set; }
    [PropConfig("کد شروع مسیر")] public List<ReportTable> ReportTables { get; set; }

    public void Mapping(Profile profile)
    {
        profile.CreateMap<TableRelation, TableRelationGetRelationsDTO>();
    }
}

public class
    TableRelationGetRelationsQueryHandler : IRequestHandler<TableRelationGetRelationsQuery,
    List<TableRelationGetRelationsDTO>>
{
    private TableRelationService TableRelationService;

    private readonly Application.Core.Permission_core.ReportFieldPolicy policy;
    public TableRelationGetRelationsQueryHandler(TableRelationService tableRelationService,Application.Core.Permission_core.ReportFieldPolicy policy)
    {
        TableRelationService = tableRelationService;
        this.policy=policy;
    }

    public async Task<List<TableRelationGetRelationsDTO>> Handle(TableRelationGetRelationsQuery request,
        CancellationToken cancellationToken)
    {
        await policy.RequireSource(request.TargetTableGUID,cancellationToken);
        List<TableRelationGetRelationsDTO> Data =
            await TableRelationService.GetNewReportTables(request.ReportGUID, request.TargetTableGUID,cancellationToken);

        foreach (var item in Data)
        {
            item.ReportTables = new List<ReportTable>();
        }

        return Data;
    }
}