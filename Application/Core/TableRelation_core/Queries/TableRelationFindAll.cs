using Application.Core.Report_core.Queries;


namespace Application.Core.TableRelation_core.Queries;

public record TableRelationFindAllQuery : IRequest<List<TableRelationFindAllDTO>>
{

}

public record TableRelationFindAllDTO : IMapFrom<TableRelation>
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
    public string? SrcTableName { get; init; }
    public string? DestTableName { get; init; }
    public List<JoinCondition> Conditions { get; init; } = new();



    public void Mapping(Profile profile)
    {
        profile.CreateMap<TableRelation, TableRelationFindAllDTO>();
    }
}

public class
    TableRelationFindAllQueryHandler : IRequestHandler<TableRelationFindAllQuery,
    List<TableRelationFindAllDTO>>
{
    private TableRelationService TableRelationService;
    public TableRelationFindAllQueryHandler(TableRelationService TableRelationService)
    {
        this.TableRelationService = TableRelationService;
    }

    public async Task<List<TableRelationFindAllDTO>> Handle(TableRelationFindAllQuery request,
        CancellationToken cancellationToken)
    {
        
        var rows=await TableRelationService.Table.AsNoTracking().ToListAsync(cancellationToken);
        var sources=await TableRelationService.db.Table.AsNoTracking().ToDictionaryAsync(t=>t.GUID,t=>t.Name+" ("+t.Schema+"."+t.EnName+")",cancellationToken);
        return rows.Select(r=>new TableRelationFindAllDTO{GUID=r.GUID,SrcTableGUID=r.SrcTableGUID,DestTableGUID=r.DestTableGUID,SrcKey=r.SrcKey,DestKey=r.DestKey,SrcTableName=sources.GetValueOrDefault(r.SrcTableGUID),DestTableName=sources.GetValueOrDefault(r.DestTableGUID),Conditions=JoinConditionSql.Read(r.JoinConditionsJson)}).ToList();
    }
}



