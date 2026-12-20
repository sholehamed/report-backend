using Application.Common.Models;
using Application.Common.Utility.Security;

namespace Application.Core.Report_core.Queries;

public record ReportGetResultQuery : IRequest<PaginatedList<object>>
{

    public Guid ReportGuid { get; set; }
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 10;
    public List<RuntimeValue>? Filters { get; init; }
    public LegacyPivotRequest? Pivot { get; init; }
    public string? SavedPivotRevision { get; init; }
    public bool UseSavedPivot { get; init; }

    public ReportGetResultQuery(Guid ReportGuid,int PageNumber,int PageSize)
    {
        this.ReportGuid = ReportGuid;
        this.PageNumber = PageNumber;
        this.PageSize = PageSize;
    }
    public ReportGetResultQuery()
    {

    }
}



public sealed record ReportPreviewQuery(Guid ReportGuid,int PageNumber=1,int PageSize=25,IReadOnlyList<RuntimeValue>? Filters=null,LegacyPivotRequest? Pivot=null,string? SavedPivotRevision=null,bool UseSavedPivot=false):IRequest<ReportPreviewDto>;
public sealed record ReportPreviewDto(IReadOnlyList<TableConfig> Columns,IReadOnlyList<object> Data,int TotalCount,int PageNumber,int PageSize,int TotalPages)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ReportAdvancedPivotResult? Pivot{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LegacyPivotRequest? SavedPivot{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PivotRevision{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PivotConfigured{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ChartData>? PivotCharts{get;init;}
}

public sealed class ReportResultService(DapperRepository dapperRepository,AuthService authService,ISender mediator,Application.Repository.ExternalService externalService,IApplicationDbContext db)
{
    public async Task<List<DapperParam>> Parameters(ReportGetQueryDTO compiled)
    {
        var parameters=new List<DapperParam>{new("UserGUID",authService.GetUserGUID()),new("Username",authService.GetUsernameFromToken().Replace("Username:","").Trim())};
        parameters.AddRange(compiled.Parameters);
        if(compiled.RequiresOrgLocation)parameters.Add(new("CurrentOrgLocationGUID",await externalService.GetCurrentOrgLocation()));
        return parameters;
    }
    public async Task RequirePivotRevision(Guid id,string revision,CancellationToken ct)
    {
        var row=await db.Report.AsNoTracking().Where(r=>r.GUID==id).Select(r=>new{r.DesignerSettingsJson}).SingleOrDefaultAsync(ct);
        if(row==null||revision!=DesignerSettingsDocument.Revision(row.DesignerSettingsJson))
            throw new Application.Common.Exceptions.ServiceExeption("نسخه جدول متقاطع تغییر کرده است؛ گزارش را بازخوانی کنید.");
    }
    public async Task<ReportPreviewDto> Read(Guid reportId,int page,int size,CancellationToken ct,IReadOnlyList<RuntimeValue>? filters=null,LegacyPivotRequest? pivot=null,string? savedPivotRevision=null,bool useSavedPivot=false)
    {
        if(page<1 || size<1 || size>500)
            throw new Application.Common.Exceptions.ServiceExeption("شماره صفحه و تعداد رکورد معتبر نیست (حداکثر ۵۰۰).");
        var compiled=await mediator.Send(new ReportGetQueryQuery(reportId,filters),ct);
        // The report viewer executes the stored output type; existing raw-page
        // consumers and ad-hoc authoring requests remain backward compatible.
        if(useSavedPivot)
        {
            if(pivot!=null||savedPivotRevision!=null)
                throw new Application.Common.Exceptions.ServiceExeption("نوع خروجی گزارش معتبر نیست.");
            if(compiled.PivotConfigured)
                savedPivotRevision=compiled.PivotRevision;
            if(compiled.PivotConfigured&&(savedPivotRevision==null||compiled.SavedPivot==null))
                throw new Application.Common.Exceptions.ServiceExeption("طرح جدول متقاطع در دسترس نیست؛ طرح گزارش را بازبینی کنید.");
        }
        if(savedPivotRevision!=null)
        {
            if(pivot!=null||savedPivotRevision!=compiled.PivotRevision||compiled.SavedPivot==null)
                throw new Application.Common.Exceptions.ServiceExeption("طرح ذخیره‌شده جدول متقاطع در دسترس نیست یا تغییر کرده است.");
            pivot=compiled.SavedPivot;
        }
        var parameters=await Parameters(compiled);
        if(pivot!=null)
        {
            var result=await LegacyReportPivot.Read(reportId,compiled,pivot,parameters,dapperRepository.Connection,ct);
            IReadOnlyList<ChartData>? charts=null;
            if(useSavedPivot)
            {
                var json=await db.Report.AsNoTracking().Where(r=>r.GUID==reportId).Select(r=>r.ChartsJson).SingleOrDefaultAsync(ct);
                charts=ChartDocument.ProjectSavedPivot(json,pivot,result);
            }
            if(savedPivotRevision!=null)await RequirePivotRevision(reportId,savedPivotRevision,ct);
            return new(compiled.Columns,Array.Empty<object>(),(int)result.SourceRows,page,size,0)
                {Pivot=result,SavedPivot=compiled.SavedPivot,PivotRevision=compiled.PivotRevision,PivotConfigured=compiled.PivotConfigured,PivotCharts=charts};
        }
        parameters.Add(new("reportOffset",ReportPagingSql.Offset(page,size)));
        parameters.Add(new("reportPageSize",size));
        var (count,rows)=await dapperRepository.GetReportPageAsync(ReportPagingSql.BuildBatch(compiled.Query,compiled.Sort),parameters,ct);
        return new(compiled.Columns,rows,count,page,size,(int)Math.Ceiling(count/(double)size)){SavedPivot=compiled.SavedPivot,PivotRevision=compiled.PivotRevision,PivotConfigured=compiled.PivotConfigured};
    }
}
public sealed class ReportPreviewHandler(ReportResultService service):IRequestHandler<ReportPreviewQuery,ReportPreviewDto>
{
    public Task<ReportPreviewDto> Handle(ReportPreviewQuery request,CancellationToken ct)=>service.Read(request.ReportGuid,request.PageNumber,request.PageSize,ct,request.Filters,request.Pivot,request.SavedPivotRevision,request.UseSavedPivot);
}
public sealed class ReportGetResultHandler(ReportResultService service):IRequestHandler<ReportGetResultQuery,PaginatedList<object>>
{
    public async Task<PaginatedList<object>> Handle(ReportGetResultQuery request,CancellationToken ct)
    {
        var result=await service.Read(request.ReportGuid,request.PageNumber,request.PageSize,ct,request.Filters);
        return new PaginatedList<object>(result.Data,result.TotalCount,result.PageNumber,result.PageSize);
    }
}
