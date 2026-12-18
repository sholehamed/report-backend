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



public sealed record ReportPreviewQuery(Guid ReportGuid,int PageNumber=1,int PageSize=25,IReadOnlyList<RuntimeValue>? Filters=null,LegacyPivotRequest? Pivot=null):IRequest<ReportPreviewDto>;
public sealed record ReportPreviewDto(IReadOnlyList<TableConfig> Columns,IReadOnlyList<object> Data,int TotalCount,int PageNumber,int PageSize,int TotalPages)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ReportAdvancedPivotResult? Pivot{get;init;}
}

public sealed class ReportResultService(DapperRepository dapperRepository,AuthService authService,ISender mediator,Application.Repository.ExternalService externalService)
{
    public async Task<List<DapperParam>> Parameters(ReportGetQueryDTO compiled)
    {
        var parameters=new List<DapperParam>{new("UserGUID",authService.GetUserGUID()),new("Username",authService.GetUsernameFromToken().Replace("Username:","").Trim())};
        parameters.AddRange(compiled.Parameters);
        if(compiled.RequiresOrgLocation)parameters.Add(new("CurrentOrgLocationGUID",await externalService.GetCurrentOrgLocation()));
        return parameters;
    }
    public async Task<ReportPreviewDto> Read(Guid reportId,int page,int size,CancellationToken ct,IReadOnlyList<RuntimeValue>? filters=null,LegacyPivotRequest? pivot=null)
    {
        if(page<1 || size<1 || size>500)
            throw new Application.Common.Exceptions.ServiceExeption("شماره صفحه و تعداد رکورد معتبر نیست (حداکثر ۵۰۰).");
        var compiled=await mediator.Send(new ReportGetQueryQuery(reportId,filters),ct);
        var parameters=await Parameters(compiled);
        if(pivot!=null)
        {
            var result=await LegacyReportPivot.Read(reportId,compiled,pivot,parameters,dapperRepository.Connection,ct);
            return new(compiled.Columns,Array.Empty<object>(),(int)result.SourceRows,page,size,0){Pivot=result};
        }
        parameters.Add(new("reportOffset",ReportPagingSql.Offset(page,size)));
        parameters.Add(new("reportPageSize",size));
        var (count,rows)=await dapperRepository.GetReportPageAsync(ReportPagingSql.BuildBatch(compiled.Query,compiled.Sort),parameters,ct);
        return new(compiled.Columns,rows,count,page,size,(int)Math.Ceiling(count/(double)size));
    }
}
public sealed class ReportPreviewHandler(ReportResultService service):IRequestHandler<ReportPreviewQuery,ReportPreviewDto>
{
    public Task<ReportPreviewDto> Handle(ReportPreviewQuery request,CancellationToken ct)=>service.Read(request.ReportGuid,request.PageNumber,request.PageSize,ct,request.Filters,request.Pivot);
}
public sealed class ReportGetResultHandler(ReportResultService service):IRequestHandler<ReportGetResultQuery,PaginatedList<object>>
{
    public async Task<PaginatedList<object>> Handle(ReportGetResultQuery request,CancellationToken ct)
    {
        var result=await service.Read(request.ReportGuid,request.PageNumber,request.PageSize,ct,request.Filters);
        return new PaginatedList<object>(result.Data,result.TotalCount,result.PageNumber,result.PageSize);
    }
}
