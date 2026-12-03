using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;
using Application.Common.Exceptions;
using Application.Core.Permission_core;

namespace Application.Core.Report_core.Queries;

// ReportField identifies an available field in a particular source instance.
// OutputColumnDefinition independently identifies an ordered output expression.
public sealed record OutputColumnDefinition(Guid Guid,Guid ReportFieldGuid,string Mode,string? Label,
    [property:JsonPropertyName("caseDefinition")] FieldCase? CaseDefinition,string? SortDirection=null,int? SortPriority=null,List<AggregateCondition>? AggregateConditions=null,ReportFormula? Formula=null);
public sealed record OutputSourceField(Guid Guid,Guid FieldGuid,Guid? ReportTableGuid,string SourceName,string Name,string EnName,string FieldType,string? SourceLabel=null,string? SourceAlias=null);
public sealed record OutputColumnsDto(Guid ReportGuid,string ReportName,string Revision,IReadOnlyList<OutputSourceField> Fields,
    IReadOnlyList<OutputColumnDefinition> Columns,int HiddenColumnCount);
public sealed record GetOutputColumnsQuery(Guid ReportGuid):IRequest<OutputColumnsDto>;
public sealed record SaveOutputColumnsCommand(Guid ReportGuid,string Revision,List<OutputColumnDefinition> Columns):IRequest<OutputColumnsDto>;

public static class OutputColumnDocument
{
    private static readonly JsonSerializerOptions Options=new(JsonSerializerDefaults.Web);
    public static string Write(IReadOnlyList<OutputColumnDefinition> columns)=>JsonSerializer.Serialize(columns,Options);
    public static List<OutputColumnDefinition>? Read(string? json)
    {
        if(json==null)return null;
        try{return JsonSerializer.Deserialize<List<OutputColumnDefinition>>(json,Options)
            ?? throw new ServiceExeption("ساختار ستون‌های گزارش معتبر نیست.");}
        catch(JsonException){throw new ServiceExeption("ساختار ستون‌های گزارش معتبر نیست.");}
    }
    public static List<OutputColumnDefinition> Legacy(IEnumerable<ReportField> fields)=>fields.Where(f=>f.IsActive)
        .OrderBy(f=>f.Gorder).ThenBy(f=>f.GUID)
        .Select(f=>new OutputColumnDefinition(f.GUID,f.GUID,f.OutputMode??"raw",f.OutputLabel,ReportOutputSql.ReadCase(f.CaseDefinitionJson))).ToList();
    public static string Revision(string? stored,IReadOnlyList<OutputColumnDefinition> columns)=>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((stored==null?"legacy:":"explicit:")+(stored??Write(columns)))));
    public static string Alias(Guid id)=>"col_"+id.ToString("N");
    public static void Validate(IReadOnlyList<OutputColumnDefinition>? columns)
    {
        if(columns==null || columns.Count>500 || columns.Any(c=>c==null || c.Guid==Guid.Empty || c.ReportFieldGuid==Guid.Empty) ||
            columns.Select(c=>c.Guid).Distinct().Count()!=columns.Count)
            throw new ServiceExeption("شناسه یا تعداد ستون‌های خروجی معتبر نیست (حداکثر ۵۰۰ ستون).");
        foreach(var c in columns)ReportFormulaSql.Validate(c);
        if(columns.Any(c=>string.IsNullOrWhiteSpace(c.Label)||c.Label.Trim().Length>256))
            throw new ServiceExeption("عنوان هر ستون خروجی الزامی و حداکثر ۲۵۶ کاراکتر است.");
    }
}

public sealed class OutputColumnsService(IApplicationDbContext db,ReportFieldPolicy policy,SqlSourceMetadata metadata)
{
    private async Task<List<OutputColumnDefinition>> Definitions(Report report,CancellationToken ct)
    {
        var stored=OutputColumnDocument.Read(report.OutputColumnsJson);
        if(stored!=null)return stored;
        var fields=await db.ReportField.AsNoTracking().Where(f=>f.ReportGUID==report.GUID && f.IsActive)
            .Include(f=>f.Field).ToListAsync(ct);
        // Preserve a saved legacy CASE and give every migrated column an explicit label.
        return OutputColumnDocument.Legacy(fields).Select(c=>c with{Label=string.IsNullOrWhiteSpace(c.Label)?
            fields.First(f=>f.GUID==c.ReportFieldGuid).Field.Name:c.Label}).ToList();
    }
    public async Task<OutputColumnsDto> Read(Guid id,CancellationToken ct)
    {
        var report=await db.Report.AsNoTracking().SingleOrDefaultAsync(r=>r.GUID==id,ct)??throw new ServiceExeption("گزارش یافت نشد.");
        var role=policy.Role;
        var rows=await policy.VisibleReportFields(role).AsNoTracking().Where(f=>f.ReportGUID==id)
            .Include(f=>f.Field).Include(f=>f.ReportTable).OrderBy(f=>f.Gorder).ThenBy(f=>f.GUID).ToListAsync(ct);
        var labels=await ReportSourceLabels.Read(db,id,report.TargetTableGUID,ct);
        var available=rows.Select(f=>{
            var label=labels.GetValueOrDefault(f.ReportTableGUID??Guid.Empty);
            return new OutputSourceField(f.GUID,f.FieldGUID,f.ReportTableGUID,
                label?.Path??f.ReportTable?.ParentTableAlias??"جدول مبنا",f.Field.Name,f.Field.EnName,f.Field.FieldType,label?.Label,label?.Alias);
        }).ToList();
        var definitions=await Definitions(report,ct);
        var permitted=available.Select(f=>f.Guid).ToHashSet();
        var visible=ReportOutputVisibility.Select(definitions,permitted);
        return new(id,report.Name,OutputColumnDocument.Revision(report.OutputColumnsJson,definitions),available,visible,definitions.Count-visible.Count);
    }
    public async Task<OutputColumnsDto> Save(SaveOutputColumnsCommand request,CancellationToken ct)
    {
        OutputColumnDocument.Validate(request.Columns);
        var report=await db.Report.SingleOrDefaultAsync(r=>r.GUID==request.ReportGuid,ct)??throw new ServiceExeption("گزارش یافت نشد.");
        var previous=await Definitions(report,ct);
        if(request.Revision!=OutputColumnDocument.Revision(report.OutputColumnsJson,previous))
            throw new ServiceExeption("تنظیمات گزارش تغییر کرده است؛ صفحه را بازخوانی کنید.");
        var role=policy.Role;
        // Never silently remove hidden columns when a restricted role saves a full document.
        var ids=previous.Concat(request.Columns).SelectMany(ReportFormulaSql.Dependencies).Distinct().ToArray();
        var rows=new List<ReportField>();
        foreach(var chunk in ids.Chunk(500))
            rows.AddRange(await policy.VisibleReportFields(role).AsNoTracking().Where(f=>f.ReportGUID==report.GUID && chunk.Contains(f.GUID))
                .Include(f=>f.Field).ThenInclude(f=>f.Table).ThenInclude(t=>t.SqlDatabase).ToListAsync(ct));
        if(rows.Count!=ids.Length)throw new ServiceExeption("یک یا چند ستون قبلی یا جدید خارج از دسترسی نقش جاری است.");
        var map=rows.ToDictionary(f=>f.GUID);
        var joins=await db.ReportTable.AsNoTracking().Where(t=>t.ReportGUID==report.GUID).ToDictionaryAsync(t=>t.GUID,ct);
        static SourceReference Reference(Field f)=>new(f.Table.SqlDatabase.EnName,f.Table.Schema,f.Table.EnName);
        var physical=await metadata.ReadAsync(request.Columns.SelectMany(ReportFormulaSql.Dependencies).Distinct().Select(id=>Reference(map[id].Field)),ct);
        var output=new List<OutputSqlColumn>();var parameters=new List<DapperParam>();
        (ReportField Row,string Alias,int Type) Resolve(Guid id)
        {
            var row=map[id];
            var source=Reference(row.Field);string alias;
            if(row.ReportTableGUID is Guid joinId)
            {
                if(!joins.TryGetValue(joinId,out var join)||join.ParentTableGUID!=row.Field.TableGUID)throw new ServiceExeption("ارتباط منبع ستون معتبر نیست.");
                alias=join.ParentTableAlias;
            }
            else
            {
                if(row.Field.TableGUID!=report.TargetTableGUID)throw new ServiceExeption("منبع ستون مبنا معتبر نیست.");
                alias=source.Name;
            }
            var column=physical[source].Columns.FirstOrDefault(c=>c.ColumnName==row.Field.EnName)
                ??throw new ServiceExeption("ستون در منبع SQL موجود نیست.");
            return (row,alias,column.SystemTypeId);
        }
        FilterBinding Bind(Guid id){var r=Resolve(id);return new(SqlSourceMetadata.Quote(r.Alias)+"."+SqlSourceMetadata.Quote(r.Row.Field.EnName),r.Type);}
        foreach(var definition in request.Columns)
        {
            var r=Resolve(definition.ReportFieldGuid);
            output.Add(definition.Mode=="formula"?ReportFormulaSql.Build(definition,OutputColumnDocument.Alias(definition.Guid),r.Row.Field.Name,Bind,parameters):
                ReportOutputSql.Build(r.Alias,r.Row.Field.EnName,OutputColumnDocument.Alias(definition.Guid),r.Row.Field.Name,r.Type,
                new OutputSettings(definition.Mode,definition.Label,definition.CaseDefinition),parameters));
        }
        if(output.Count>0){ReportOutputSql.Compose(output);ReportResultRules.Compile(request.Columns,output,parameters);}
        report.OutputColumnsJson=OutputColumnDocument.Write(request.Columns.Select(c=>c with{Label=c.Label!.Trim()}).ToList());
        try{await db.SaveChangesAsync(ct);}
        catch(DbUpdateConcurrencyException){throw new ServiceExeption("تنظیمات هم‌زمان تغییر کرده است؛ دوباره بارگذاری کنید.");}
        return await Read(request.ReportGuid,ct);
    }
}
public sealed class GetOutputColumnsHandler(OutputColumnsService service):IRequestHandler<GetOutputColumnsQuery,OutputColumnsDto>
{
    public Task<OutputColumnsDto> Handle(GetOutputColumnsQuery request,CancellationToken ct)=>service.Read(request.ReportGuid,ct);
}
public sealed class SaveOutputColumnsHandler(OutputColumnsService service):IRequestHandler<SaveOutputColumnsCommand,OutputColumnsDto>
{
    public Task<OutputColumnsDto> Handle(SaveOutputColumnsCommand request,CancellationToken ct)=>service.Save(request,ct);
}
