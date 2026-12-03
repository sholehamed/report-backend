using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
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
    private readonly SqlSourceMetadata metadata;

    public ReportTableInsertRelationsCommandHandler(TableRelationService tableRelationService, ReportTableService reportTableService, ReportFieldService reportFieldService, Application.Core.Permission_core.ReportFieldPolicy policy,SqlSourceMetadata metadata)
    {
        TableRelationService = tableRelationService;
        ReportTableService = reportTableService;
        ReportFieldService = reportFieldService;
        this.policy = policy;
        this.metadata=metadata;
    }

    public async Task<Guid> Handle(ReportTableInsertRelationsCommand request, CancellationToken cancellationToken)
    {
        await policy.RequireSource(request.TargetTableGUID,cancellationToken);
        var db=ReportTableService.db;
        var report=await db.Report.SingleOrDefaultAsync(r=>r.GUID==request.ReportGUID,cancellationToken)
            ??throw new ServiceExeption("گزارش یافت نشد.");
        List<TableRelationGetRelationsDTO> relationDatas =
            await TableRelationService.GetNewReportTables(request.ReportGUID, request.TargetTableGUID,cancellationToken);

        var dto=relationDatas.SingleOrDefault(a=>a.Hash==request.Hash)
            ??throw new ServiceExeption("مسیر ارتباط تغییر کرده است؛ دوباره مسیر را انتخاب کنید.");
        var joins=dto.ReportTables;
        // Validate actual key columns again; registration may predate schema changes.
        var ids=joins.SelectMany(j=>new[]{j.ChildTableGUID!.Value,j.ParentTableGUID!.Value}).Distinct().ToList();
        var tables=await db.Table.AsNoTracking().Where(t=>ids.Contains(t.GUID)).Include(t=>t.SqlDatabase).ToDictionaryAsync(t=>t.GUID,cancellationToken);
        static SourceReference Ref(Table t)=>new(t.SqlDatabase.EnName,t.Schema,t.EnName);
        var physical=await metadata.ReadAsync(tables.Values.Select(Ref),cancellationToken);
        foreach(var j in joins)
        {
            if(!tables.TryGetValue(j.ChildTableGUID!.Value,out var child)||!tables.TryGetValue(j.ParentTableGUID!.Value,out var parent)
                ||!physical[Ref(child)].Columns.Any(c=>c.ColumnName==j.ChildColumnName)
                ||!physical[Ref(parent)].Columns.Any(c=>c.ColumnName==j.ParentColumnName))
                throw new ServiceExeption("ستون ارتباط در منبع SQL موجود نیست.");
            JoinConditionSql.Compile(j.JoinConditionsJson,physical[Ref(child)],physical[Ref(parent)],j.ChildTableAlias,j.ParentTableAlias,new());
        }
        var targetIds=joins.Select(j=>j.ParentTableGUID!.Value).Distinct().ToList();
        var fields=await db.Field.AsNoTracking().Where(f=>targetIds.Contains(f.TableGUID)).OrderBy(f=>f.EnName).ToListAsync(cancellationToken);
        var order=await db.ReportField.Where(f=>f.ReportGUID==request.ReportGUID).Select(f=>(int?)f.Gorder).MaxAsync(cancellationToken)??0;
        db.ReportTable.AddRange(joins);
        foreach(var join in joins)
            foreach(var field in fields.Where(f=>f.TableGUID==join.ParentTableGUID))
                db.ReportField.Add(new ReportField{ReportGUID=request.ReportGUID,ReportTableGUID=join.GUID,FieldGUID=field.GUID,Gorder=++order,IsActive=false});
        // One EF SaveChanges transaction for joins and available fields; do not change existing output document.
        var settings=DesignerSettingsDocument.Read(report.DesignerSettingsJson);
        report.DesignerSettingsJson=DesignerSettingsDocument.Write(settings with{GraphRevision=Guid.NewGuid()});
        try{await db.SaveChangesAsync(cancellationToken);}catch(DbUpdateConcurrencyException){throw new ServiceExeption("نقشه هم‌زمان تغییر کرده است؛ مسیرها را بازخوانی کنید.");}
        return joins.Last().GUID;
    }
}
