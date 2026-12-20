using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Permission_core;

namespace Application.Core.Report_core.Queries;

public sealed record DesignerPosition(double X,double Y,double? Width=null,double? Height=null);
public sealed record DesignerSettings(Dictionary<Guid,DesignerPosition> Positions,Dictionary<Guid,string> JoinModes,Guid? GraphRevision=null,Dictionary<Guid,RelatedSelection>? RelatedSelections=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] LegacyPivotRequest? Pivot=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ReportPrintTemplate? PrintTemplate=null);
public sealed record RelatedSelectionSummary(int? Limit,int ConditionCount);
public sealed record DesignerSettingsDto(string Revision,DesignerSettings Settings,Dictionary<Guid,RelatedSelectionSummary>? RelatedSummary=null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LegacyPivotRequest? SavedPivot{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PrintFontDescriptor>? PrintFonts{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ReportPrintFontPreview? PrintFont{get;init;}
}
public sealed record GetDesignerSettingsQuery(Guid ReportGuid,bool IncludePrintFonts=false,string? FontFamilyId=null,string? FontVersionId=null):IRequest<DesignerSettingsDto>;
public sealed record SaveDesignerSettingsCommand(Guid ReportGuid,string Revision,Dictionary<Guid,DesignerPosition>? Positions,Guid? JoinGuid,string? JoinMode,LegacyPivotUpdate? PivotUpdate=null,ReportPrintTemplateUpdate? PrintTemplateUpdate=null):IRequest<DesignerSettingsDto>;

public static class DesignerSettingsDocument
{
    private static readonly JsonSerializerOptions Options=new(JsonSerializerDefaults.Web);
    public static DesignerSettings Read(string? json)
    {
        if(json==null)return new(new(),new());
        try{
            var settings=JsonSerializer.Deserialize<DesignerSettings>(json,Options);
            if(settings?.Positions==null||settings.JoinModes==null)throw new ServiceExeption("تنظیمات نقشه معتبر نیست.");
            return settings;
        }catch(JsonException){throw new ServiceExeption("تنظیمات نقشه معتبر نیست.");}
    }
    public static string Write(DesignerSettings settings)=>JsonSerializer.Serialize(settings,Options);
    public static string Revision(string? json)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json??"")));
    public static string JoinKeyword(string? mode)=>mode switch{null or "inner"=>"INNER JOIN","left"=>"LEFT JOIN",_=>throw new ServiceExeption("نوع ارتباط معتبر نیست.")};
    public static string Mode(DesignerSettings settings,Guid id)=>settings.JoinModes.GetValueOrDefault(id)??"inner";
    private static bool ValidSize(double? value,double min,double max)=>value==null||(double.IsFinite(value.Value)&&value.Value>=min&&value.Value<=max);
    public static void ValidatePositions(Dictionary<Guid,DesignerPosition> positions,IReadOnlySet<Guid> nodes)
    {
        if(positions.Count>nodes.Count||positions.Any(p=>!nodes.Contains(p.Key)||p.Value==null||!double.IsFinite(p.Value.X)||!double.IsFinite(p.Value.Y)||p.Value.X<0||p.Value.Y<0||p.Value.X>100000||p.Value.Y>100000||!ValidSize(p.Value.Width,300,1200)||!ValidSize(p.Value.Height,220,1000)))
            throw new ServiceExeption("موقعیت منابع معتبر نیست.");
    }
}

public sealed class DesignerSettingsService(IApplicationDbContext db,ReportFieldPolicy policy,OutputColumnsService outputs,ISender sender,ReportPrintFontService? fonts=null)
{
    private static DesignerSettingsDto Dto(Report report,IReadOnlySet<Guid> ids)
    {
        var settings=DesignerSettingsDocument.Read(report.DesignerSettingsJson);
        return new(DesignerSettingsDocument.Revision(report.DesignerSettingsJson),new(
            settings.Positions.Where(p=>ids.Contains(p.Key)).ToDictionary(p=>p.Key,p=>p.Value),
            settings.JoinModes.Where(p=>p.Key!=Guid.Empty&&ids.Contains(p.Key)).ToDictionary(p=>p.Key,p=>p.Value),settings.GraphRevision,PrintTemplate:settings.PrintTemplate),
            (settings.RelatedSelections??new()).Where(p=>p.Key!=Guid.Empty&&ids.Contains(p.Key)&&p.Value!=null)
                .ToDictionary(p=>p.Key,p=>new RelatedSelectionSummary(p.Value.Limit,p.Value.Conditions?.Count??0)));
    }
    public async Task<DesignerSettingsDto> Read(Guid id,CancellationToken ct,bool includePrintFonts=false,string? fontFamilyId=null,string? fontVersionId=null)
    {
        _=policy.Role;
        var report=await db.Report.AsNoTracking().SingleOrDefaultAsync(r=>r.GUID==id,ct)??throw new ServiceExeption("گزارش یافت نشد.");
        await policy.RequireSource(report.TargetTableGUID,ct);
        var ids=(await db.ReportTable.AsNoTracking().Where(j=>j.ReportGUID==id).Select(j=>j.GUID).ToListAsync(ct)).ToHashSet();
        ids.Add(Guid.Empty);
        var dto=Dto(report,ids);
        if(includePrintFonts||fontFamilyId!=null||fontVersionId!=null)
        {
            if((await outputs.Read(id,ct)).HiddenColumnCount>0)throw new ServiceExeption("دریافت فونت قالب برای نقش جاری مجاز نیست.");
            var service=fonts??throw new ServiceExeption("فونت قالب چاپ در دسترس نیست.");
            if(includePrintFonts)dto=dto with{PrintFonts=await service.List(ct)};
            if(fontFamilyId!=null||fontVersionId!=null)
                dto=dto with{PrintFont=await service.Preview(IndependentPrintFontRegistryContract.Reference(fontFamilyId??"",fontVersionId??""),ct)};
        }
        return dto;
    }
    public async Task<DesignerSettingsDto> Save(SaveDesignerSettingsCommand cmd,CancellationToken ct)
    {
        _=policy.Role;
        var report=await db.Report.SingleOrDefaultAsync(r=>r.GUID==cmd.ReportGuid,ct)??throw new ServiceExeption("گزارش یافت نشد.");
        await policy.RequireSource(report.TargetTableGUID,ct);
        if(cmd.Revision!=DesignerSettingsDocument.Revision(report.DesignerSettingsJson))
            throw new ServiceExeption("تنظیمات نقشه تغییر کرده است؛ بازخوانی کنید.");
        var joins=await db.ReportTable.AsNoTracking().Where(j=>j.ReportGUID==cmd.ReportGuid).ToListAsync(ct);
        var ids=joins.Select(j=>j.GUID).ToHashSet();ids.Add(Guid.Empty);
        var output=await outputs.Read(cmd.ReportGuid,ct);
        if(output.HiddenColumnCount>0)throw new ServiceExeption("ویرایش تنظیمات با نقش جاری مجاز نیست.");
        var stored=DesignerSettingsDocument.Read(report.DesignerSettingsJson);
        var current=Dto(report,ids).Settings with{RelatedSelections=stored.RelatedSelections,Pivot=stored.Pivot,PrintTemplate=stored.PrintTemplate};
        if(cmd.PrintTemplateUpdate is {} templateChange)
        {
            if(cmd.Positions!=null||cmd.JoinGuid.HasValue||cmd.JoinMode!=null||cmd.PivotUpdate!=null||
                (templateChange.Remove?templateChange.Definition!=null:templateChange.Definition==null))
                throw new ServiceExeption("درخواست ذخیره قالب چاپ معتبر نیست.");
            current=current with{PrintTemplate=templateChange.Remove?null:ReportPrintTemplateContract.Validate(templateChange.Definition!)};
            if(current.PrintTemplate?.Font is {} reference)
                _=await (fonts??throw new ServiceExeption("فونت قالب چاپ در دسترس نیست.")).Preview(reference,ct);
            report.DesignerSettingsJson=DesignerSettingsDocument.Write(current);
            try{await db.SaveChangesAsync(ct);}catch(DbUpdateConcurrencyException){throw new ServiceExeption("تنظیمات هم‌زمان تغییر کرده است؛ بازخوانی کنید.");}
            return Dto(report,ids);
        }
        if(cmd.PivotUpdate is {} change)
        {
            if(cmd.Positions!=null||cmd.JoinGuid.HasValue||cmd.JoinMode!=null||
                (change.Remove?(change.Definition!=null||(change.Filters?.Count??0)>0):change.Definition==null))
                throw new ServiceExeption("درخواست ذخیره جدول متقاطع معتبر نیست.");
            if(change.Remove)current=current with{Pivot=null};
            else
            {
                var compiled=await sender.Send(new ReportGetQueryQuery(cmd.ReportGuid,change.Filters),ct);
                var definition=change.Definition??throw new ServiceExeption("طرح جدول متقاطع معتبر نیست.");
                _=LegacyReportPivot.SelectColumns(compiled.Columns,definition);
                current=current with{Pivot=definition with{Measures=definition.Measures.Select(m=>m with{Label=m.Label.Trim()}).ToArray()}};
            }
            report.DesignerSettingsJson=DesignerSettingsDocument.Write(current);
            try{await db.SaveChangesAsync(ct);}catch(DbUpdateConcurrencyException){throw new ServiceExeption("تنظیمات هم‌زمان تغییر کرده است؛ بازخوانی کنید.");}
            return Dto(report,ids) with{SavedPivot=current.Pivot};
        }
        if(cmd.Positions==null&&!cmd.JoinGuid.HasValue)throw new ServiceExeption("تغییری ارسال نشده است.");
        if(cmd.Positions!=null)
        {
            DesignerSettingsDocument.ValidatePositions(cmd.Positions,ids);
            current=current with{Positions=cmd.Positions};
        }
        if(cmd.JoinGuid.HasValue)
        {
            var join=joins.SingleOrDefault(j=>j.GUID==cmd.JoinGuid.Value)??throw new ServiceExeption("ارتباط یافت نشد.");
            if(cmd.JoinMode is not ("inner" or "left"))throw new ServiceExeption("نوع ارتباط معتبر نیست.");
            // Do not change semantics for a report that uses a source outside the designer's grants.
            var used=joins.Select(j=>j.ParentTableGUID??Guid.Empty).Append(report.TargetTableGUID).Distinct().ToList();
            var allowed=policy.AllowedFields(policy.Role);
            foreach(var chunk in used.Chunk(500))
            {
                var permitted=await allowed.Where(f=>chunk.Contains(f.TableGUID)).Select(f=>f.TableGUID).Distinct().ToListAsync(ct);
                if(permitted.Count!=chunk.Length)throw new ServiceExeption("ویرایش ارتباط برای نقش جاری مجاز نیست.");
            }
            if(current.RelatedSelections?.GetValueOrDefault(join.GUID) is { } selection)
                await policy.ValidateReport(cmd.ReportGuid,ct,RelatedSelectionSql.Dependencies(selection),false);
            if(cmd.JoinMode=="inner")current.JoinModes.Remove(join.GUID);else current.JoinModes[join.GUID]=cmd.JoinMode;
        }
        else if(cmd.JoinMode!=null)throw new ServiceExeption("شناسه ارتباط الزامی است.");
        report.DesignerSettingsJson=DesignerSettingsDocument.Write(current);
        try{await db.SaveChangesAsync(ct);}catch(DbUpdateConcurrencyException){throw new ServiceExeption("تنظیمات هم‌زمان تغییر کرده است؛ بازخوانی کنید.");}
        return Dto(report,ids);
    }
}
public sealed class GetDesignerSettingsHandler(DesignerSettingsService s):IRequestHandler<GetDesignerSettingsQuery,DesignerSettingsDto>
{public Task<DesignerSettingsDto> Handle(GetDesignerSettingsQuery r,CancellationToken ct)=>s.Read(r.ReportGuid,ct,r.IncludePrintFonts,r.FontFamilyId,r.FontVersionId);}
public sealed class SaveDesignerSettingsHandler(DesignerSettingsService s):IRequestHandler<SaveDesignerSettingsCommand,DesignerSettingsDto>
{public Task<DesignerSettingsDto> Handle(SaveDesignerSettingsCommand r,CancellationToken ct)=>s.Save(r,ct);}
