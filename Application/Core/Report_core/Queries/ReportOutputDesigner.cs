using Application.Common.Exceptions;
using Application.Core.Permission_core;

namespace Application.Core.Report_core.Queries;

public sealed record OutputFieldDto(Guid Guid,Guid FieldGuid,Guid? ReportTableGuid,string SourceName,string Name,string EnName,string FieldType,
    bool IsActive,int Gorder,string Mode,string? Label,FieldCase? Case);
public sealed record OutputDesignDto(Guid ReportGuid,string ReportName,IReadOnlyList<OutputFieldDto> Fields,int HiddenActiveCount);
public sealed record OutputFieldChange(Guid Guid,bool IsActive,int Gorder,string? Mode,string? Label,FieldCase? Case);
public sealed record GetOutputDesignQuery(Guid ReportGuid):IRequest<OutputDesignDto>;
public sealed record SaveOutputDesignCommand(Guid ReportGuid,List<OutputFieldChange> Fields):IRequest<OutputDesignDto>;

public sealed class OutputDesignService(IApplicationDbContext db,ReportFieldPolicy policy,SqlSourceMetadata metadata)
{
    public async Task<OutputDesignDto> Read(Guid reportId,CancellationToken ct)
    {
        var role=policy.Role;
        var report=await db.Report.AsNoTracking().SingleOrDefaultAsync(r=>r.GUID==reportId,ct)
            ?? throw new ServiceExeption("گزارش یافت نشد.");
        var permitted=policy.VisibleReportFields(role).Where(r=>r.ReportGUID==reportId);
        var rows=await permitted.AsNoTracking().Include(r=>r.Field).Include(r=>r.ReportTable)
            .OrderBy(r=>r.Gorder).ThenBy(r=>r.GUID).ToListAsync(ct);
        var root=await db.Table.AsNoTracking().Where(t=>t.GUID==report.TargetTableGUID).Select(t=>t.Name).SingleOrDefaultAsync(ct)??"جدول مبنا";
        var fields=rows.Select(r=>new OutputFieldDto(r.GUID,r.FieldGUID,r.ReportTableGUID,r.ReportTable==null?root:r.ReportTable.ParentTableAlias,
            r.Field.Name,r.Field.EnName,r.Field.FieldType,r.IsActive,r.Gorder,r.OutputMode??"raw",r.OutputLabel,ReportOutputSql.ReadCase(r.CaseDefinitionJson))).ToList();
        var total=await db.ReportField.CountAsync(r=>r.ReportGUID==reportId && r.IsActive,ct);
        return new OutputDesignDto(reportId,report.Name,fields,total-fields.Count(f=>f.IsActive));
    }

    public async Task<OutputDesignDto> Save(SaveOutputDesignCommand request,CancellationToken ct)
    {
        if(request.Fields==null || request.Fields.Count==0 || request.Fields.Count>500 || request.Fields.Select(f=>f.Guid).Distinct().Count()!=request.Fields.Count)
            throw new ServiceExeption("فهرست ستون‌ها معتبر نیست (حداکثر ۵۰۰ ستون در هر ذخیره).");
        if(request.Fields.Any(f=>f.Guid==Guid.Empty || f.Gorder<0 || f.Gorder>1000000))throw new ServiceExeption("ترتیب یا شناسه ستون معتبر نیست.");
        var report=await db.Report.AsNoTracking().SingleOrDefaultAsync(r=>r.GUID==request.ReportGuid,ct)??throw new ServiceExeption("گزارش یافت نشد.");
        if(report.OutputColumnsJson!=null)throw new ServiceExeption("این گزارش از ساختار جدید ستون‌های خروجی استفاده می‌کند.");
        var role=policy.Role;
        var ids=request.Fields.Select(f=>f.Guid).ToList();
        var rows=await policy.VisibleReportFields(role).Where(r=>r.ReportGUID==request.ReportGuid && ids.Contains(r.GUID))
            .Include(r=>r.Field).ThenInclude(f=>f.Table).ThenInclude(t=>t.SqlDatabase).ToListAsync(ct);
        if(rows.Count!=ids.Count)throw new ServiceExeption("یک یا چند ستون متعلق به گزارش نیست یا دسترسی ندارد.");
        var joinMap=await db.ReportTable.AsNoTracking().Where(t=>t.ReportGUID==request.ReportGuid).ToDictionaryAsync(t=>t.GUID,ct);
        static SourceReference Reference(Field f)=>new(f.Table.SqlDatabase.EnName,f.Table.Schema,f.Table.EnName);
        var physical=await metadata.ReadAsync(rows.Select(r=>Reference(r.Field)),ct);
        var map=rows.ToDictionary(r=>r.GUID);
        var parameters=new List<DapperParam>();
        foreach(var change in request.Fields)
        {
            var row=map[change.Guid];
            var source=Reference(row.Field);
            string alias;
            if(row.ReportTableGUID is Guid joinId)
            {
                if(!joinMap.TryGetValue(joinId,out var join) || join.ParentTableGUID!=row.Field.TableGUID)throw new ServiceExeption("منبع ستون معتبر نیست.");
                alias=join.ParentTableAlias;
            }
            else
            {
                if(row.Field.TableGUID!=report.TargetTableGUID)throw new ServiceExeption("منبع ستون مبنا معتبر نیست.");
                alias=source.Name;
            }
            var column=physical[source].Columns.FirstOrDefault(c=>c.ColumnName==row.Field.EnName)
                ??throw new ServiceExeption("ستون در منبع SQL موجود نیست.");
            ReportOutputSql.Build(alias,row.Field.EnName,alias+"_"+row.Field.EnName,row.Field.Name,column.SystemTypeId,
                new OutputSettings(change.Mode,change.Label,change.Case),parameters);
        }
        foreach(var change in request.Fields)
        {
            var row=map[change.Guid];
            row.IsActive=change.IsActive;row.Gorder=change.Gorder;
            row.OutputMode=string.IsNullOrWhiteSpace(change.Mode)||change.Mode=="raw"?null:change.Mode;
            row.OutputLabel=string.IsNullOrWhiteSpace(change.Label)?null:change.Label.Trim();
            row.CaseDefinitionJson=ReportOutputSql.WriteCase(change.Case);
        }
        await db.SaveChangesAsync(ct);
        return await Read(request.ReportGuid,ct);
    }
}
public sealed class GetOutputDesignHandler(OutputDesignService service):IRequestHandler<GetOutputDesignQuery,OutputDesignDto>
{
    public Task<OutputDesignDto> Handle(GetOutputDesignQuery request,CancellationToken ct)=>service.Read(request.ReportGuid,ct);
}
public sealed class SaveOutputDesignHandler(OutputDesignService service):IRequestHandler<SaveOutputDesignCommand,OutputDesignDto>
{
    public Task<OutputDesignDto> Handle(SaveOutputDesignCommand request,CancellationToken ct)=>service.Save(request,ct);
}
