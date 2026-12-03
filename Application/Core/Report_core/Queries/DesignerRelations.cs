using Application.Common.Exceptions;
using Application.Core.Permission_core;

namespace Application.Core.Report_core.Queries;

// All inputs are semantic field/source identifiers; physical SQL identifiers are resolved only here.
public sealed record DesignerRelationFieldsQuery(Guid ReportGuid,Guid TargetGuid):IRequest<IReadOnlyList<DesignerItem>>;
public sealed record DesignerRelationMutationResult(DesignerItem? DetachedSource);
public sealed record DesignerRelationMutationCommand(Guid ReportGuid,string Revision,string Operation,
    Guid? JoinGuid=null,Guid? FromFieldGuid=null,Guid? ToFieldGuid=null,Guid? TargetTableGuid=null,string? JoinMode=null):IRequest<DesignerRelationMutationResult>;

public sealed class DesignerRelationFieldsHandler(IApplicationDbContext db,ReportFieldPolicy policy)
    :IRequestHandler<DesignerRelationFieldsQuery,IReadOnlyList<DesignerItem>>
{
    public async Task<IReadOnlyList<DesignerItem>> Handle(DesignerRelationFieldsQuery request,CancellationToken ct)
    {
        var root=await db.Report.AsNoTracking().Where(r=>r.GUID==request.ReportGuid)
            .Select(r=>new{r.TargetTableGUID,r.TargetTable.SqlDatabaseGUID}).SingleOrDefaultAsync(ct)
            ??throw new ServiceExeption("گزارش یافت نشد.");
        await policy.RequireSource(root.TargetTableGUID,ct);
        var rows=await policy.AllowedFields(policy.Role).Where(f=>f.TableGUID==request.TargetGuid&&f.Table.SqlDatabaseGUID==root.SqlDatabaseGUID)
            .OrderBy(f=>f.Name).ThenBy(f=>f.GUID).ToListAsync(ct);
        return rows.Select((f,i)=>new DesignerItem(f.GUID,SemanticLabels.Title(f.Name,f.EnName,"فیلد "+(i+1)))).ToList();
    }
}

public static class DesignerRelationTree
{
    // Recompute levels after reparenting, rejecting cycles, duplicate aliases and orphan branches.
    public static void Relevel(string rootAlias,Guid rootTable,IReadOnlyList<ReportTable> joins)
    {
        var aliases=new Dictionary<string,(Guid Table,int Level)>(StringComparer.OrdinalIgnoreCase){{rootAlias,(rootTable,1)}};
        var remaining=joins.ToList();
        while(remaining.Count>0)
        {
            var progress=false;
            foreach(var join in remaining.ToList())
            {
                var parent=string.IsNullOrWhiteSpace(join.ChildTableAlias)&&join.ChildTableGUID==rootTable?rootAlias:join.ChildTableAlias;
                if(string.IsNullOrWhiteSpace(parent)||!aliases.TryGetValue(parent,out var from))continue;
                if(join.ChildTableGUID!=from.Table||!join.ParentTableGUID.HasValue||string.IsNullOrWhiteSpace(join.ParentTableAlias)
                    ||!aliases.TryAdd(join.ParentTableAlias,(join.ParentTableGUID.Value,from.Level+1)))
                    throw new ServiceExeption("ساختار ارتباط منابع معتبر نیست.");
                join.Level=from.Level+1;remaining.Remove(join);progress=true;
            }
            if(!progress)throw new ServiceExeption("ارتباط حلقوی یا منبع بدون مسیر معتبر مجاز نیست.");
        }
    }
}

public sealed class DesignerRelationMutationHandler(IApplicationDbContext db,ReportFieldPolicy policy,OutputColumnsService outputs,TableRelationService relations)
    :IRequestHandler<DesignerRelationMutationCommand,DesignerRelationMutationResult>
{
    public async Task<DesignerRelationMutationResult> Handle(DesignerRelationMutationCommand cmd,CancellationToken ct)
    {
        var report=await db.Report.Include(r=>r.TargetTable).SingleOrDefaultAsync(r=>r.GUID==cmd.ReportGuid,ct)
            ??throw new ServiceExeption("گزارش یافت نشد.");
        await policy.RequireSource(report.TargetTableGUID,ct);
        if(cmd.Revision!=DesignerSettingsDocument.Revision(report.DesignerSettingsJson))
            throw new ServiceExeption("نقشه تغییر کرده است؛ بازخوانی کنید.");
        var joins=await db.ReportTable.Where(j=>j.ReportGUID==cmd.ReportGuid).ToListAsync(ct);
        foreach(var id in joins.Select(j=>j.ParentTableGUID??Guid.Empty).Distinct())await policy.RequireSource(id,ct);
        var output=await outputs.Read(cmd.ReportGuid,ct);
        if(output.HiddenColumnCount>0)throw new ServiceExeption("ویرایش ساختار با نقش جاری مجاز نیست.");
        var outputIds=output.Columns.SelectMany(ReportFormulaSql.Dependencies).Distinct().ToHashSet();
        await policy.ValidateReport(cmd.ReportGuid,ct,outputIds,report.FilterDesignJson==null);
        var filterIds=report.FilterDesignJson==null?new List<Guid>():ReportFilterSql.FieldIds(ReportFilterSql.Read(report.FilterDesignJson));
        foreach(var id in filterIds)await policy.RequireReportField(cmd.ReportGuid,id,ct);
        var settings=DesignerSettingsDocument.Read(report.DesignerSettingsJson);
        var existing=cmd.JoinGuid.HasValue?joins.SingleOrDefault(j=>j.GUID==cmd.JoinGuid.Value):null;
        if(cmd.JoinGuid.HasValue&&existing==null)throw new ServiceExeption("ارتباط یافت نشد.");
        DesignerItem? detached=null;
        if(cmd.Operation is "delete" or "detach")
        {
            if(existing==null)throw new ServiceExeption("منبع اصلی قابل حذف نیست.");
            if(joins.Any(j=>j.GUID!=existing.GUID&&string.Equals(j.ChildTableAlias,existing.ParentTableAlias,StringComparison.OrdinalIgnoreCase)))
                throw new ServiceExeption("ابتدا منابع وابسته را حذف کنید.");
            var fields=await db.ReportField.Where(f=>f.ReportGUID==cmd.ReportGuid&&f.ReportTableGUID==existing.GUID).ToListAsync(ct);
            var ids=fields.Select(f=>f.GUID).ToHashSet();
            if(outputIds.Overlaps(ids)||filterIds.Any(ids.Contains)||
               (report.OutputColumnsJson==null&&fields.Any(f=>f.IsActive))||
               await db.ConditionGroup.AnyAsync(c=>c.ReportGUID==cmd.ReportGuid&&c.TargetFieldGUID.HasValue&&ids.Contains(c.TargetFieldGUID.Value),ct))
                throw new ServiceExeption("ابتدا ستون‌ها، محاسبات و شرط‌های وابسته به این منبع را حذف کنید.");
            if(cmd.Operation=="detach")
            {
                var table=await db.Table.AsNoTracking().SingleOrDefaultAsync(t=>t.GUID==existing.ParentTableGUID,ct)
                    ??throw new ServiceExeption("منبع مقصد یافت نشد.");
                detached=new DesignerItem(table.GUID,SemanticLabels.Title(table.Name,table.EnName,"منبع اطلاعاتی"));
            }
            db.ReportField.RemoveRange(fields);db.ReportTable.Remove(existing);
            if(settings.RelatedSelections?.GetValueOrDefault(existing.GUID) is { } selection)
                await policy.ValidateReport(cmd.ReportGuid,ct,RelatedSelectionSql.Dependencies(selection),false);
            settings.RelatedSelections?.Remove(existing.GUID);
            settings.Positions.Remove(existing.GUID);settings.JoinModes.Remove(existing.GUID);
        }
        else if(cmd.Operation=="connect")
        {
            if(!cmd.FromFieldGuid.HasValue||!cmd.ToFieldGuid.HasValue||cmd.JoinMode is not ("inner" or "left"))
                throw new ServiceExeption("دو فیلد و نوع ارتباط را انتخاب کنید.");
            var allowed=policy.AllowedFields(policy.Role);
            var visible=policy.VisibleReportFields(policy.Role).Where(f=>f.ReportGUID==cmd.ReportGuid).Include(f=>f.Field);
            var from=await visible.SingleOrDefaultAsync(f=>f.GUID==cmd.FromFieldGuid.Value,ct)
                ??throw new ServiceExeption("فیلد مبدا معتبر نیست.");
            var fromNode=from.ReportTableGUID.HasValue?joins.SingleOrDefault(j=>j.GUID==from.ReportTableGUID.Value):null;
            var fromTable=fromNode?.ParentTableGUID??report.TargetTableGUID;
            if((from.ReportTableGUID.HasValue&&fromNode==null)||from.Field.TableGUID!=fromTable)
                throw new ServiceExeption("منبع مبدا معتبر نیست.");
            var fromAlias=fromNode?.ParentTableAlias??report.TargetTable.EnName;
            Field targetField;
            if(existing!=null)
            {
                if(cmd.TargetTableGuid.HasValue||fromNode?.GUID==existing.GUID)
                    throw new ServiceExeption("ارتباط به همان منبع معتبر نیست.");
                var to=await visible.SingleOrDefaultAsync(f=>f.GUID==cmd.ToFieldGuid.Value&&f.ReportTableGUID==existing.GUID,ct)
                    ??throw new ServiceExeption("فیلد مقصد معتبر نیست.");
                if(settings.RelatedSelections?.GetValueOrDefault(existing.GUID) is { } selection)
                {
                    await policy.ValidateReport(cmd.ReportGuid,ct,RelatedSelectionSql.Dependencies(selection),false);
                    if(!string.Equals(existing.ChildTableAlias,fromAlias,StringComparison.OrdinalIgnoreCase)||existing.ChildTableGUID!=fromTable)
                        throw new ServiceExeption("ابتدا تنظیمات انتخاب رکورد مرتبط را پاک کنید.");
                }
                targetField=to.Field;
                if(targetField.TableGUID!=existing.ParentTableGUID)throw new ServiceExeption("منبع مقصد معتبر نیست.");
                if(JoinConditionSql.Read(existing.JoinConditionsJson).Count>0&&
                    (!string.Equals(existing.ChildTableAlias,fromAlias,StringComparison.OrdinalIgnoreCase)||existing.ChildTableGUID!=fromTable))
                    throw new ServiceExeption("تغییر مبدا ارتباط دارای شروط ثابت مجاز نیست.");
            }
            else
            {
                if(!cmd.TargetTableGuid.HasValue)throw new ServiceExeption("منبع مقصد را انتخاب کنید.");
                targetField=await allowed.SingleOrDefaultAsync(f=>f.GUID==cmd.ToFieldGuid.Value&&f.TableGUID==cmd.TargetTableGuid.Value,ct)
                    ??throw new ServiceExeption("فیلد مقصد معتبر نیست.");
            }
            if(!await db.Table.AnyAsync(t=>t.GUID==targetField.TableGUID&&t.SqlDatabaseGUID==report.TargetTable.SqlDatabaseGUID,ct))
                throw new ServiceExeption("منابع باید از یک مجموعه اطلاعات باشند.");
            await relations.ValidateKeys(fromTable,targetField.TableGUID,from.Field.EnName,targetField.EnName,ct,
                conditionsJson:existing?.JoinConditionsJson,validateDuplicate:false);
            var join=existing;
            if(join==null)
            {
                if(joins.Count>=100)throw new ServiceExeption("حداکثر ۱۰۰ منبع مرتبط مجاز است.");
                var alias="src_"+Guid.NewGuid().ToString("N");
                join=new ReportTable{ReportGUID=cmd.ReportGuid,ParentTableGUID=targetField.TableGUID,ParentTableAlias=alias};
                joins.Add(join);db.ReportTable.Add(join);
                var fields=await db.Field.AsNoTracking().Where(f=>f.TableGUID==targetField.TableGUID&&!f.IsDelete).OrderBy(f=>f.EnName).ToListAsync(ct);
                var order=await db.ReportField.Where(f=>f.ReportGUID==cmd.ReportGuid).Select(f=>(int?)f.Gorder).MaxAsync(ct)??0;
                foreach(var field in fields)db.ReportField.Add(new ReportField{ReportGUID=cmd.ReportGuid,ReportTableGUID=join.GUID,FieldGUID=field.GUID,Gorder=++order,IsActive=false});
            }
            join.ChildTableGUID=fromTable;join.ChildTableAlias=fromAlias;join.ChildColumnName=from.Field.EnName;
            join.ParentColumnName=targetField.EnName;join.TableRelationGUID=null;
            DesignerRelationTree.Relevel(report.TargetTable.EnName,report.TargetTableGUID,joins);
            if(cmd.JoinMode=="left")settings.JoinModes[join.GUID]="left";else settings.JoinModes.Remove(join.GUID);
        }
        else throw new ServiceExeption("عملیات ارتباط معتبر نیست.");
        // Force a new optimistic-concurrency version even for key-only changes.
        report.DesignerSettingsJson=DesignerSettingsDocument.Write(settings with{GraphRevision=Guid.NewGuid()});
        try{await db.SaveChangesAsync(ct);}catch(DbUpdateConcurrencyException){throw new ServiceExeption("گزارش هم‌زمان تغییر کرده است؛ بازخوانی کنید.");}
        return new DesignerRelationMutationResult(detached);
    }
}
