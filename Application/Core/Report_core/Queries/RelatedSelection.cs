using Application.Common.Exceptions;
using System.Text.Json.Serialization;
using Application.Core.Permission_core;

namespace Application.Core.Report_core.Queries;

// Only report field GUIDs cross the designer boundary. Registered relation predicates remain mandatory.
public sealed record RelatedSort(Guid FieldGuid,string Direction,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] List<FieldTransformation>? Transformations=null);
public sealed record RelatedCondition(Guid FieldGuid,string Operator,Guid? OtherFieldGuid,List<string>? Values,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] List<FieldTransformation>? Transformations=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] List<FieldTransformation>? OtherTransformations=null);
public sealed record RelatedSelection(int? Limit,List<RelatedSort> Sort,List<RelatedCondition> Conditions);
public sealed record RelatedSelectionDto(string Revision,RelatedSelection Selection);
public sealed record GetRelatedSelectionQuery(Guid ReportGuid,Guid JoinGuid):IRequest<RelatedSelectionDto>;
public sealed record SaveRelatedSelectionCommand(Guid ReportGuid,Guid JoinGuid,string Revision,RelatedSelection Selection):IRequest<RelatedSelectionDto>;
public sealed record RelatedField(Guid Guid,Guid? JoinGuid,string Column);

public static class RelatedSelectionSql
{
    public static RelatedSelection Empty()=>new(null,new(),new());
    public static Guid[] Dependencies(RelatedSelection selection)
    {
        if(selection.Sort==null||selection.Conditions==null||selection.Sort.Any(s=>s==null)||selection.Conditions.Any(c=>c==null))
            throw new ServiceExeption("تنظیمات انتخاب رکورد معتبر نیست.");
        if(selection.Sort.Count>10||selection.Conditions.Count>40||selection.Limit is <1 or >1000||
            (selection.Limit.HasValue&&selection.Sort.Count==0)||(!selection.Limit.HasValue&&selection.Sort.Count!=0))
            throw new ServiceExeption("تعداد رکورد یا ترتیب انتخاب معتبر نیست.");
        if(selection.Sort.Select(s=>s.FieldGuid).Distinct().Count()!=selection.Sort.Count||selection.Sort.Any(s=>s.Direction is not ("asc" or "desc")))
            throw new ServiceExeption("ترتیب انتخاب معتبر نیست.");
        return selection.Sort.Select(s=>s.FieldGuid).Concat(selection.Conditions.SelectMany(c=>c.OtherFieldGuid.HasValue?new[]{c.FieldGuid,c.OtherFieldGuid.Value}:new[]{c.FieldGuid})).Distinct().ToArray();
    }
    public static string Build(string mode,string tableSql,string srcAlias,string destAlias,string srcKey,string destKey,
        SqlSourceInfo src,SqlSourceInfo dest,IReadOnlyList<string> mandatory,RelatedSelection? selection,
        IReadOnlyDictionary<Guid,RelatedField> fields,Guid? srcJoin,Guid destJoin,List<DapperParam> parameters)
    {
        string Q(string alias,string col)=>SqlSourceMetadata.Quote(alias)+"."+SqlSourceMetadata.Quote(col);
        var predicates=new List<string>{Q(destAlias,destKey)+"="+Q(srcAlias,srcKey)};
        predicates.AddRange(mandatory);
        var ordering=new List<string>();
        if(selection!=null)
        {
            _=Dependencies(selection);
            RelatedField Resolve(Guid id)=>fields.TryGetValue(id,out var field)&&(field.JoinGuid==srcJoin||field.JoinGuid==destJoin)
                ?field:throw new ServiceExeption("فیلد انتخاب رکورد متعلق به رابطه نیست یا دسترسی ندارد.");
            string Side(RelatedField f)=>f.JoinGuid==destJoin?"dest":"src";
            var conditions=new List<JoinCondition>();
            foreach(var c in selection.Conditions)
            {
                var field=Resolve(c.FieldGuid);
                var other=c.OtherFieldGuid.HasValue?Resolve(c.OtherFieldGuid.Value):null;
                conditions.Add(new(Side(field),field.Column,c.Operator,other==null?"value":"column",other==null?null:Side(other),other?.Column,c.Values,c.Transformations,c.OtherTransformations));
            }
            predicates.AddRange(JoinConditionSql.Compile(JoinConditionSql.Write(conditions),src,dest,srcAlias,destAlias,parameters));
            foreach(var s in selection.Sort)
            {
                var field=Resolve(s.FieldGuid);
                var column=dest.Columns.FirstOrDefault(c=>c.ColumnName==field.Column);
                if(field.JoinGuid!=destJoin||column==null||column.SystemTypeId is not (36 or 40 or 41 or 42 or 43 or 48 or 52 or 56 or 58 or 59 or 60 or 61 or 62 or 104 or 106 or 108 or 122 or 127 or 165 or 167 or 173 or 175 or 189 or 231 or 239))
                    throw new ServiceExeption("فیلد مرتب سازی رکورد مرتبط معتبر نیست.");
                var operand=ReportExpressionSql.Apply(new(Q(destAlias,column.ColumnName),column.SystemTypeId),s.Transformations,parameters);
                ordering.Add(operand.Sql+(s.Direction=="asc"?" ASC":" DESC"));
            }
            if(selection.Limit.HasValue)
            {
                // Add primary-key tie breakers where metadata provides them.
                foreach(var pk in dest.Columns.Where(c=>c.IsPrimaryKey))
                    if(!selection.Sort.Any(s=>Resolve(s.FieldGuid).Column==pk.ColumnName&&!(s.Transformations?.Count>0)))
                        ordering.Add(Q(destAlias,pk.ColumnName)+" ASC");
            }
        }
        var where=string.Join(" AND ",predicates);
        var alias=SqlSourceMetadata.Quote(destAlias);
        var keyword=DesignerSettingsDocument.JoinKeyword(mode);
        if(selection?.Limit is int limit)
            return (keyword=="LEFT JOIN"?"OUTER APPLY":"CROSS APPLY")+
                $" (SELECT TOP ({limit}) {alias}.* FROM {tableSql} AS {alias} WHERE {where} ORDER BY {string.Join(", ",ordering)}) AS {alias}";
        return $"{keyword} {tableSql} as {alias} on {where}";
    }
}

public sealed class RelatedSelectionService(IApplicationDbContext db,ReportFieldPolicy policy,OutputColumnsService outputs,SqlSourceMetadata metadata)
{
    public async Task<Dictionary<Guid,RelatedField>> Fields(Guid reportId,IEnumerable<Guid> ids,CancellationToken ct)
    {
        var required=ids.Distinct().ToArray();
        var result=new Dictionary<Guid,RelatedField>();
        foreach(var chunk in required.Chunk(500))
        {
            var rows=await policy.VisibleReportFields(policy.Role).AsNoTracking().Where(f=>f.ReportGUID==reportId&&chunk.Contains(f.GUID))
                .Select(f=>new RelatedField(f.GUID,f.ReportTableGUID,f.Field.EnName)).ToListAsync(ct);
            foreach(var row in rows)result[row.Guid]=row;
        }
        ReportFieldPolicy.ValidateFields(required,result.Keys);
        return result;
    }
    private async Task<(Report Report,ReportTable Join,Guid? Parent)> Context(Guid reportId,Guid joinId,CancellationToken ct)
    {
        var report=await db.Report.Include(r=>r.TargetTable).ThenInclude(t=>t.SqlDatabase).SingleOrDefaultAsync(r=>r.GUID==reportId,ct)
            ??throw new ServiceExeption("گزارش یافت نشد.");
        await policy.RequireSource(report.TargetTableGUID,ct);
        var joins=await db.ReportTable.Include(j=>j.ChildTable).ThenInclude(t=>t.SqlDatabase).Include(j=>j.ParentTable).ThenInclude(t=>t.SqlDatabase)
            .Where(j=>j.ReportGUID==reportId).ToListAsync(ct);
        var join=joins.SingleOrDefault(j=>j.GUID==joinId)??throw new ServiceExeption("ارتباط یافت نشد.");
        await policy.RequireSource(join.ChildTableGUID!.Value,ct);
        await policy.RequireSource(join.ParentTableGUID!.Value,ct);
        var alias=string.IsNullOrWhiteSpace(join.ChildTableAlias)&&join.ChildTableGUID==report.TargetTableGUID?report.TargetTable.EnName:join.ChildTableAlias;
        Guid? parent=string.Equals(alias,report.TargetTable.EnName,StringComparison.OrdinalIgnoreCase)?null:
            (joins.SingleOrDefault(j=>string.Equals(j.ParentTableAlias,alias,StringComparison.OrdinalIgnoreCase))??throw new ServiceExeption("مبدا رابطه یافت نشد.")).GUID;
        return(report,join,parent);
    }
    private async Task Validate(Guid reportId,ReportTable join,Guid? parent,RelatedSelection selection,CancellationToken ct)
    {
        var ids=RelatedSelectionSql.Dependencies(selection);
        var fields=await Fields(reportId,ids,ct);
        await policy.ValidateReport(reportId,ct,ids,false);
        static SourceReference Ref(Table t)=>new(t.SqlDatabase.EnName,t.Schema,t.EnName);
        var src=Ref(join.ChildTable);var dest=Ref(join.ParentTable);
        var physical=await metadata.ReadAsync(new[]{src,dest},ct);
        _=RelatedSelectionSql.Build("left","[validated]","src","dest",join.ChildColumnName,join.ParentColumnName,physical[src],physical[dest],Array.Empty<string>(),selection,fields,parent,join.GUID,new());
    }
    public async Task<RelatedSelectionDto> Read(GetRelatedSelectionQuery cmd,CancellationToken ct)
    {
        var (report,join,parent)=await Context(cmd.ReportGuid,cmd.JoinGuid,ct);
        var selection=DesignerSettingsDocument.Read(report.DesignerSettingsJson).RelatedSelections?.GetValueOrDefault(join.GUID)??RelatedSelectionSql.Empty();
        await Validate(cmd.ReportGuid,join,parent,selection,ct);
        return new(DesignerSettingsDocument.Revision(report.DesignerSettingsJson),selection);
    }
    public async Task<RelatedSelectionDto> Save(SaveRelatedSelectionCommand cmd,CancellationToken ct)
    {
        var (report,join,parent)=await Context(cmd.ReportGuid,cmd.JoinGuid,ct);
        if(cmd.Revision!=DesignerSettingsDocument.Revision(report.DesignerSettingsJson))throw new ServiceExeption("تنظیمات تغییر کرده است؛ بازخوانی کنید.");
        var output=await outputs.Read(cmd.ReportGuid,ct);
        if(output.HiddenColumnCount>0)throw new ServiceExeption("ویرایش ساختار با نقش جاری مجاز نیست.");
        var settings=DesignerSettingsDocument.Read(report.DesignerSettingsJson);
        var selections=settings.RelatedSelections??new();
        // A role cannot overwrite a selection that depends on a hidden field.
        if(selections.TryGetValue(join.GUID,out var existing))await Validate(cmd.ReportGuid,join,parent,existing,ct);
        if(cmd.Selection==null)throw new ServiceExeption("تنظیمات انتخاب رکورد الزامی است.");
        await Validate(cmd.ReportGuid,join,parent,cmd.Selection,ct);
        if(cmd.Selection.Limit==null&&cmd.Selection.Conditions.Count==0)selections.Remove(join.GUID);
        else selections[join.GUID]=cmd.Selection;
        report.DesignerSettingsJson=DesignerSettingsDocument.Write(settings with{RelatedSelections=selections,GraphRevision=Guid.NewGuid()});
        try{await db.SaveChangesAsync(ct);}catch(DbUpdateConcurrencyException){throw new ServiceExeption("تنظیمات هم‌زمان تغییر کرده است؛ بازخوانی کنید.");}
        return new(DesignerSettingsDocument.Revision(report.DesignerSettingsJson),cmd.Selection);
    }
}
public sealed class GetRelatedSelectionHandler(RelatedSelectionService service):IRequestHandler<GetRelatedSelectionQuery,RelatedSelectionDto>
{public Task<RelatedSelectionDto> Handle(GetRelatedSelectionQuery cmd,CancellationToken ct)=>service.Read(cmd,ct);}
public sealed class SaveRelatedSelectionHandler(RelatedSelectionService service):IRequestHandler<SaveRelatedSelectionCommand,RelatedSelectionDto>
{public Task<RelatedSelectionDto> Handle(SaveRelatedSelectionCommand cmd,CancellationToken ct)=>service.Save(cmd,ct);}
