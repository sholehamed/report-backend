using Application.Common.Exceptions;
using Application.Core.Permission_core;

namespace Application.Core.Report_core.Queries;

public sealed record FilterDesignDto(string Revision,FilterDocument Document,IReadOnlyList<FilterField> Fields);
public sealed record RuntimeFilterDto(RuntimeFilter Definition,string FieldType);
public sealed record GetFilterDesignQuery(Guid ReportGuid):IRequest<FilterDesignDto>;
public sealed record SaveFilterDesignCommand(Guid ReportGuid,string Revision,FilterDocument Document):IRequest<FilterDesignDto>;
public sealed record GetRuntimeFiltersQuery(Guid ReportGuid):IRequest<IReadOnlyList<RuntimeFilterDto>>;

public sealed class ReportFilterService(IApplicationDbContext db,ReportFieldPolicy policy,SqlSourceMetadata metadata)
{
    public async Task<FilterDocument> Document(Report report,CancellationToken ct)
    {
        if(report.FilterDesignJson!=null)return ReportFilterSql.Read(report.FilterDesignJson);
        var rows=await db.ConditionGroup.AsNoTracking().Where(c=>c.ReportGUID==report.GUID).Include(c=>c.Operator).OrderBy(c=>c.Gkey).ToListAsync(ct);
        var root=rows.FirstOrDefault(c=>c.Level==1);
        var visited=new HashSet<Guid>();
        FilterRule Convert(ConditionGroup c,int depth)
        {
            if(depth>6||!visited.Add(c.GUID))throw new ServiceExeption("ساختار شروط قدیمی معتبر نیست.");
            if(c.IsGroup)return new(c.GUID,"group",c.ConditionCombinationType==1?"and":"or",null,null,null,
                rows.Where(r=>r.PConditionGroupGUID==c.GUID).Select(r=>Convert(r,depth+1)).Where(n=>n.Kind!="group"||n.Children!.Count>0).ToList());
            return new(c.GUID,"rule",null,c.TargetFieldGUID,"legacy:"+(c.Operator?.Gkey??0),new(){c.TargetValue??""},null);
        }
        return new(root==null?new FilterRule(report.GUID,"group","and",null,null,null,new()):Convert(root,0),new());
    }
    private async Task<Report> Report(Guid id,CancellationToken ct)=>await db.Report.SingleOrDefaultAsync(r=>r.GUID==id,ct)??throw new ServiceExeption("گزارش یافت نشد.");
    public async Task<(List<FilterField> Fields,Dictionary<Guid,FilterBinding> Bindings)> Bind(Report report,IReadOnlyCollection<Guid>? only,CancellationToken ct)
    {
        var query=policy.VisibleReportFields(policy.Role).AsNoTracking().Where(f=>f.ReportGUID==report.GUID);
        if(only!=null)query=query.Where(f=>only.Contains(f.GUID));
        var rows=await query.Include(f=>f.Field).ThenInclude(f=>f.Table).ThenInclude(t=>t.SqlDatabase).Include(f=>f.ReportTable).ToListAsync(ct);
        var root=await db.Table.AsNoTracking().SingleAsync(t=>t.GUID==report.TargetTableGUID,ct);
        static SourceReference Ref(Table t)=>new(t.SqlDatabase.EnName,t.Schema,t.EnName);
        var physical=await metadata.ReadAsync(rows.Select(r=>Ref(r.Field.Table)),ct);
        var fields=new List<FilterField>();var bindings=new Dictionary<Guid,FilterBinding>();
        var labels=only==null?await ReportSourceLabels.Read(db,report.GUID,report.TargetTableGUID,ct):null;
        foreach(var r in rows)
        {
            if(r.ReportTableGUID.HasValue?(r.ReportTable==null||r.ReportTable.ReportGUID!=report.GUID||r.ReportTable.ParentTableGUID!=r.Field.TableGUID):r.Field.TableGUID!=root.GUID)continue;
            var column=physical[Ref(r.Field.Table)].Columns.FirstOrDefault(c=>c.ColumnName==r.Field.EnName);
            if(column==null)continue;
            var alias=r.ReportTable?.ParentTableAlias??root.EnName;
            fields.Add(new(r.GUID,r.Field.Name,labels?.GetValueOrDefault(r.ReportTableGUID??Guid.Empty)?.Path??(r.ReportTable==null?root.Name:alias),r.Field.EnName,ReportFilterSql.Type(column.SystemTypeId)));
            bindings[r.GUID]=new(SqlSourceMetadata.Quote(alias)+"."+SqlSourceMetadata.Quote(column.ColumnName),column.SystemTypeId);
        }
        return(fields.OrderBy(f=>f.Source).ThenBy(f=>f.Label).ToList(),bindings);
    }
    public async Task<FilterDesignDto> Design(Guid id,CancellationToken ct)
    {
        var report=await Report(id,ct);var doc=await Document(report,ct);var bound=await Bind(report,null,ct);
        if(ReportFilterSql.FieldIds(doc).Any(f=>!bound.Bindings.ContainsKey(f)))throw new ServiceExeption("برخی شروط یا فیلترهای ذخیره‌شده خارج از دسترسی نقش جاری هستند.");
        return new(ReportFilterSql.Revision(report.FilterDesignJson,doc),doc,bound.Fields);
    }
    public async Task<FilterDesignDto> Save(SaveFilterDesignCommand cmd,CancellationToken ct)
    {
        var report=await Report(cmd.ReportGuid,ct);var old=await Document(report,ct);
        if(cmd.Revision!=ReportFilterSql.Revision(report.FilterDesignJson,old))throw new ServiceExeption("تنظیمات تغییر کرده است؛ بازخوانی کنید.");
        var bound=await Bind(report,null,ct);
        if(ReportFilterSql.FieldIds(old).Any(id=>!bound.Bindings.ContainsKey(id)))throw new ServiceExeption("نقش جاری به همه شروط قبلی دسترسی ندارد.");
        if(cmd.Document==null)throw new ServiceExeption("تنظیمات فیلتر معتبر نیست.");
        ReportFilterSql.Compile(cmd.Document,bound.Bindings,null,new());
        report.FilterDesignJson=ReportFilterSql.Write(cmd.Document);
        try{await db.SaveChangesAsync(ct);}catch(DbUpdateConcurrencyException){throw new ServiceExeption("تنظیمات هم‌زمان تغییر کرده است.");}
        return new(ReportFilterSql.Revision(report.FilterDesignJson,cmd.Document),cmd.Document,bound.Fields);
    }
    public async Task<IReadOnlyList<RuntimeFilterDto>> Runtime(Guid id,CancellationToken ct)
    {
        var report=await Report(id,ct);_=policy.Role;
        if(report.FilterDesignJson==null)return Array.Empty<RuntimeFilterDto>();
        var doc=ReportFilterSql.Read(report.FilterDesignJson);var bound=await Bind(report,ReportFilterSql.FieldIds(doc),ct);
        doc=VisibleRuntime(doc,bound.Bindings);
        ReportFilterSql.Compile(doc,bound.Bindings,null,new());
        return doc.Filters.Select(f=>new RuntimeFilterDto(f,ReportFilterSql.Type(ReportFilterSql.RuntimeBinding(f,bound.Bindings,new()).SqlType))).ToList();
    }
    // Optional filters on hidden fields are not offered; fixed predicates remain fail-closed.
    private static FilterDocument VisibleRuntime(FilterDocument doc,IReadOnlyDictionary<Guid,FilterBinding> bindings)
        => doc with {Filters=doc.Filters.Where(f=>bindings.ContainsKey(f.FieldGuid)&&(!f.LookupLabelFieldGuid.HasValue||bindings.ContainsKey(f.LookupLabelFieldGuid.Value))).ToList()};
    public async Task<string> Compile(Report report,IReadOnlyList<RuntimeValue>? values,List<DapperParam> args,CancellationToken ct)
    {
        if(report.FilterDesignJson==null)
        {
            if(values?.Count>0)throw new ServiceExeption("فیلتر پویایی برای گزارش ثبت نشده است.");
            return "";
        }
        var doc=ReportFilterSql.Read(report.FilterDesignJson);var bound=await Bind(report,ReportFilterSql.FieldIds(doc),ct);
        return ReportFilterSql.Compile(VisibleRuntime(doc,bound.Bindings),bound.Bindings,values,args);
    }
}
public sealed class GetFilterDesignHandler(ReportFilterService s):IRequestHandler<GetFilterDesignQuery,FilterDesignDto>{public Task<FilterDesignDto> Handle(GetFilterDesignQuery r,CancellationToken ct)=>s.Design(r.ReportGuid,ct);}
public sealed class SaveFilterDesignHandler(ReportFilterService s):IRequestHandler<SaveFilterDesignCommand,FilterDesignDto>{public Task<FilterDesignDto> Handle(SaveFilterDesignCommand r,CancellationToken ct)=>s.Save(r,ct);}
public sealed class GetRuntimeFiltersHandler(ReportFilterService s):IRequestHandler<GetRuntimeFiltersQuery,IReadOnlyList<RuntimeFilterDto>>{public Task<IReadOnlyList<RuntimeFilterDto>> Handle(GetRuntimeFiltersQuery r,CancellationToken ct)=>s.Runtime(r.ReportGuid,ct);}
