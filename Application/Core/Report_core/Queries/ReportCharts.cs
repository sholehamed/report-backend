using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Application.Common.Exceptions;
using Application.Core.Permission_core;

namespace Application.Core.Report_core.Queries;

public sealed record ChartDefinition(Guid Guid,string Title,string Type,Guid? DimensionGuid,List<Guid> MeasureGuids,bool ShowLegend,bool ShowValues);
public sealed record ChartDesignDto(string Revision,IReadOnlyList<TableConfig> Columns,IReadOnlyList<ChartDefinition> Charts,int HiddenColumnCount=0);
public sealed record ChartSeries(string Label,IReadOnlyList<double?> Values);
public sealed record ChartData(ChartDefinition Definition,IReadOnlyList<string> Labels,IReadOnlyList<ChartSeries> Series,string? Error);
public sealed record GetChartDesignQuery(Guid ReportGuid):IRequest<ChartDesignDto>;
public sealed record SaveChartDesignCommand(Guid ReportGuid,string Revision,List<ChartDefinition> Charts):IRequest<ChartDesignDto>;
public sealed record ReadReportChartsQuery(Guid ReportGuid,Guid? ChartGuid=null,IReadOnlyList<RuntimeValue>? Filters=null):IRequest<IReadOnlyList<ChartData>>;
public sealed record PreviewChartCommand(Guid ReportGuid,ChartDefinition Chart):IRequest<ChartData>;

public static class ChartDocument
{
    private static readonly JsonSerializerOptions Options=new(JsonSerializerDefaults.Web);
    public static List<ChartDefinition> Read(string? json)=>json==null?new():JsonSerializer.Deserialize<List<ChartDefinition>>(json,Options)??throw new ServiceExeption("تنظیمات نمودار معتبر نیست.");
    public static string Write(List<ChartDefinition> charts)=>JsonSerializer.Serialize(charts,Options);
    public static string Revision(string? json)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json??"[]")));
    public static List<ChartDefinition> VisibleDesign(IEnumerable<ChartDefinition> charts,IReadOnlyCollection<Guid> visible,int hiddenColumnCount)
        // When all outputs are available, keep orphaned charts editable so the designer can repair them.
        =>hiddenColumnCount==0?charts.ToList():charts.Where(c=>ReportOutputVisibility.ChartVisible(c,visible)).ToList();
    public static void RequireFullDesign(int hiddenColumnCount)
    {
        if(hiddenColumnCount>0)throw new ServiceExeption("ویرایش نمودارهای این گزارش به دسترسی کامل ستون‌های خروجی نیاز دارد.");
    }
    public static void Validate(ChartDefinition c,IReadOnlyList<TableConfig> columns)
    {
        if(c==null||c.Guid==Guid.Empty||string.IsNullOrWhiteSpace(c.Title)||c.Title.Trim().Length>256||
            c.Type is not ("bar" or "horizontal" or "line" or "pie" or "doughnut" or "stacked" or "kpi")||
            c.MeasureGuids==null||c.MeasureGuids.Count<1||c.MeasureGuids.Count>8||c.MeasureGuids.Distinct().Count()!=c.MeasureGuids.Count)
            throw new ServiceExeption("تنظیمات نمودار معتبر نیست.");
        if(c.Type is "pie" or "doughnut" or "kpi" && c.MeasureGuids.Count!=1)throw new ServiceExeption("این نوع نمودار فقط یک مقدار عددی می‌پذیرد.");
        if(c.Type=="kpi" ? c.DimensionGuid.HasValue : !c.DimensionGuid.HasValue||!columns.Any(x=>x.OutputGuid==c.DimensionGuid))
            throw new ServiceExeption("ستون دسته‌بندی معتبر نیست.");
        if(c.MeasureGuids.Any(id=>id==c.DimensionGuid||!columns.Any(x=>x.OutputGuid==id&&x.IsNumeric)))
            throw new ServiceExeption("ستون عددی نمودار حذف شده یا معتبر نیست.");
    }
    public static ChartData Build(ChartDefinition chart,IReadOnlyList<TableConfig> columns,IReadOnlyList<object> rows)
    {
        Validate(chart,columns);
        var byId=columns.ToDictionary(c=>c.OutputGuid);
        var records=rows.Cast<IDictionary<string,object>>().ToList();
        if(chart.Type=="kpi"&&records.Count>1)throw new ServiceExeption("KPI نیاز به گزارش تک‌ردیفی دارد؛ گروه‌بندی را حذف کنید.");
        var labels=chart.DimensionGuid is Guid id?records.Select(r=>Format(r[byId[id].Name])).ToList():records.Select(_=>chart.Title).ToList();
        if(labels.Distinct(StringComparer.Ordinal).Count()!=labels.Count)throw new ServiceExeption("دسته‌بندی تکراری است؛ گروه‌بندی گزارش را مطابق نمودار تنظیم کنید.");
        var series=chart.MeasureGuids.Select(id=>new ChartSeries(byId[id].PersianName,records.Select(r=>Number(r[byId[id].Name])).ToList())).ToList();
        if(chart.Type is "pie" or "doughnut" && series.Any(s=>s.Values.Any(v=>v<0)))throw new ServiceExeption("نمودار دایره‌ای مقدار منفی نمی‌پذیرد.");
        return new(chart,labels,series,null);
    }
    private static string Format(object? value)=>value==null||value==DBNull.Value?"(NULL)":Convert.ToString(value,CultureInfo.InvariantCulture)??"";
    private static double? Number(object? value)
    {
        if(value==null||value==DBNull.Value)return null;
        if(value is not (byte or short or int or long or decimal or float or double))throw new ServiceExeption("مقدار نمودار عددی نیست.");
        var number=Convert.ToDouble(value,CultureInfo.InvariantCulture);
        if(!double.IsFinite(number))throw new ServiceExeption("مقدار عددی نمودار معتبر نیست.");
        return number;
    }
    public static string BuildSql(string sql,IReadOnlyList<TableConfig> columns,IReadOnlyList<ResultSort>? sort=null)
    {
        // Reject over-limit datasets instead of drawing a misleading partial chart.
        var projection=string.Join(",",columns.Select(c=>"[chart_rows]."+SqlSourceMetadata.Quote(c.Name)));
        return "SELECT TOP (1001) "+projection+" FROM ("+sql.Trim().TrimEnd(';')+") AS [chart_rows]"+ReportResultRules.OrderClause(sort,"chart_rows");
    }
}

public sealed class ReportChartService(IApplicationDbContext db,ISender sender,ReportResultService execution,DapperRepository dapper,ReportFieldPolicy policy,OutputColumnsService outputs)
{
    private async Task<Report> Report(Guid id,CancellationToken ct)=>await db.Report.SingleOrDefaultAsync(r=>r.GUID==id,ct)??throw new ServiceExeption("گزارش یافت نشد.");
    public async Task<ChartDesignDto> Design(Guid id,CancellationToken ct)
    {
        var report=await Report(id,ct);var compiled=await sender.Send(new ReportGetQueryQuery(id),ct);
        var output=await outputs.Read(id,ct);
        var charts=ChartDocument.VisibleDesign(ChartDocument.Read(report.ChartsJson),compiled.Columns.Select(c=>c.OutputGuid).ToHashSet(),output.HiddenColumnCount);
        return new(ChartDocument.Revision(report.ChartsJson),SemanticLabels.PublicColumns(compiled.Columns),charts,output.HiddenColumnCount);
    }
    public async Task<ChartDesignDto> Save(SaveChartDesignCommand cmd,CancellationToken ct)
    {
        var report=await Report(cmd.ReportGuid,ct);
        ChartDocument.RequireFullDesign((await outputs.Read(cmd.ReportGuid,ct)).HiddenColumnCount);
        if(cmd.Revision!=ChartDocument.Revision(report.ChartsJson))throw new ServiceExeption("تنظیمات نمودار تغییر کرده است؛ بازخوانی کنید.");
        if(cmd.Charts==null||cmd.Charts.Count>20||cmd.Charts.Any(c=>c==null)||cmd.Charts.Select(c=>c.Guid).Distinct().Count()!=cmd.Charts.Count)
            throw new ServiceExeption("حداکثر ۲۰ نمودار با شناسه مستقل مجاز است.");
        var compiled=await sender.Send(new ReportGetQueryQuery(cmd.ReportGuid),ct);
        foreach(var chart in cmd.Charts)ChartDocument.Validate(chart,compiled.Columns);
        report.ChartsJson=ChartDocument.Write(cmd.Charts.Select(c=>c with{Title=c.Title.Trim()}).ToList());
        try{await db.SaveChangesAsync(ct);}catch(DbUpdateConcurrencyException){throw new ServiceExeption("تنظیمات هم‌زمان تغییر کرده است.");}
        return new(ChartDocument.Revision(report.ChartsJson),SemanticLabels.PublicColumns(compiled.Columns),ChartDocument.Read(report.ChartsJson));
    }
    public async Task<IReadOnlyList<ChartData>> Read(Guid id,Guid? chartGuid,CancellationToken ct,ChartDefinition? draft=null,IReadOnlyList<RuntimeValue>? filters=null)
    {
        var report=await Report(id,ct);
        // Empty chart list must still resolve the current role; report access remains the existing gateway responsibility.
        _=policy.Role;
        var charts=draft!=null?new List<ChartDefinition>{draft}:ChartDocument.Read(report.ChartsJson);
        if(chartGuid.HasValue)charts=charts.Where(c=>c.Guid==chartGuid.Value).ToList();
        if(chartGuid.HasValue&&charts.Count==0)throw new ServiceExeption("نمودار یافت نشد.");
        if(charts.Count==0)return Array.Empty<ChartData>();
        var compiled=await sender.Send(new ReportGetQueryQuery(id,filters),ct);
        // Stored charts referencing hidden columns are not returned (including their titles).
        if(draft==null)
        {
            var visible=compiled.Columns.Select(c=>c.OutputGuid).ToHashSet();
            charts=charts.Where(c=>ReportOutputVisibility.ChartVisible(c,visible)).ToList();
        }
        var results=new Dictionary<Guid,ChartData>();var valid=new List<ChartDefinition>();
        foreach(var c in charts)
        {
            try{ChartDocument.Validate(c,compiled.Columns);valid.Add(c);}
            catch(ServiceExeption e){results[c.Guid]=new(c,Array.Empty<string>(),Array.Empty<ChartSeries>(),e.Message);}
        }
        if(valid.Count>0)
        {
            var ids=valid.SelectMany(c=>c.MeasureGuids.Concat(c.DimensionGuid.HasValue?new[]{c.DimensionGuid.Value}:Array.Empty<Guid>())).ToHashSet();
            var columns=compiled.Columns.Where(c=>ids.Contains(c.OutputGuid)).ToList();
            var rows=await dapper.GetChartRowsAsync(ChartDocument.BuildSql(compiled.Query,columns,compiled.Sort),await execution.Parameters(compiled),ct);
            foreach(var c in valid)
            {
                try{
                    if(rows.Count>1000)throw new ServiceExeption("بیش از ۱۰۰۰ ردیف برای نمودار وجود دارد؛ گزارش را گروه‌بندی یا محدود کنید.");
                    results[c.Guid]=ChartDocument.Build(c,columns,rows);
                }catch(ServiceExeption e){results[c.Guid]=new(c,Array.Empty<string>(),Array.Empty<ChartSeries>(),e.Message);}
            }
        }
        return charts.Select(c=>results[c.Guid]).ToList();
    }
}
public sealed class GetChartDesignHandler(ReportChartService s):IRequestHandler<GetChartDesignQuery,ChartDesignDto>{public Task<ChartDesignDto> Handle(GetChartDesignQuery r,CancellationToken ct)=>s.Design(r.ReportGuid,ct);}
public sealed class SaveChartDesignHandler(ReportChartService s):IRequestHandler<SaveChartDesignCommand,ChartDesignDto>{public Task<ChartDesignDto> Handle(SaveChartDesignCommand r,CancellationToken ct)=>s.Save(r,ct);}
public sealed class ReadReportChartsHandler(ReportChartService s):IRequestHandler<ReadReportChartsQuery,IReadOnlyList<ChartData>>{public Task<IReadOnlyList<ChartData>> Handle(ReadReportChartsQuery r,CancellationToken ct)=>s.Read(r.ReportGuid,r.ChartGuid,ct,filters:r.Filters);}
public sealed class PreviewChartHandler(ReportChartService s):IRequestHandler<PreviewChartCommand,ChartData>{public async Task<ChartData> Handle(PreviewChartCommand r,CancellationToken ct)=>(await s.Read(r.ReportGuid,null,ct,r.Chart)).Single();}
