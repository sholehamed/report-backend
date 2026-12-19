
using Application.Common.Models;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public record ReportWithPaginationQuery : PageFilter<Report, ReportWithPaginationDTO>
{
    // Explicit opt-in preserves the existing legacy API's paging behavior.
    public bool IncludeIndependent { get; init; }
}

public record ReportWithPaginationDTO : IMapFrom<Report>
{

    [PropConfig("عنوان")]
    public string Name { get; init; }

    [PropConfig("کلید")]
    public Guid GUID { get; init; }

    public string ReportKind { get; init; } = "standard";


    public void Mapping(Profile profile)
    {
        profile.CreateMap<Report, ReportWithPaginationDTO>().ForMember(d=>d.ReportKind,o=>o.Ignore());
    }
}

public class
    ReportWithPaginationQueryHandler : IRequestHandler<ReportWithPaginationQuery,
    PaginatedList<ReportWithPaginationDTO>>
{
    private ReportService ReportService;
    private readonly IndependentReportDesignStore independent;
    public ReportWithPaginationQueryHandler(ReportService ReportService,IndependentReportDesignStore independent)
    {
        this.ReportService = ReportService;
        this.independent = independent;
    }

    public async Task<PaginatedList<ReportWithPaginationDTO>> Handle(ReportWithPaginationQuery request,
        CancellationToken cancellationToken)
    {
        IQueryable<Report> queryable = ReportService.Table;
        return request.IncludeIndependent
            ?await ReportLibrary.Read(queryable,independent,request,cancellationToken)
            :await request.ToPaging(queryable,ReportService.mapper);
    }
}



// Project only list-safe fields, then concatenate before filtering, sorting and paging.
// No design metadata, source names, parameters or connection data are returned.
internal static class ReportLibrary
{
    private static ServiceExeption Denied()=>new("درخواست فهرست گزارش‌ها معتبر نیست یا دسترسی تغییر کرده است.");
    internal static async Task<PaginatedList<ReportWithPaginationDTO>> Read(IQueryable<Report> ordinary,
        IndependentReportDesignStore independent,ReportWithPaginationQuery request,CancellationToken ct)
    {
        if(request.PageNumber<1||request.PageSize<1||(long)(request.PageNumber-1)*request.PageSize>int.MaxValue||
            request.Filters==null||request.Filters.Count>20)throw Denied();
        var scope=await independent.TryInventoryScope();
        var rows=ordinary.AsNoTracking().Select(r=>new{r.GUID,r.Name,r.Created,ReportKind="standard"});
        if(scope.HasValue)
            rows=rows.Concat(independent.Inventory(scope.Value).Select(r=>new{r.GUID,r.Name,r.Created,ReportKind="independent"}));
        foreach(var filter in request.Filters)
        {
            if(filter==null)throw Denied();
            if(string.IsNullOrWhiteSpace(filter.Value))continue;
            if(!string.Equals(filter.FilterBy,"name",StringComparison.OrdinalIgnoreCase)||filter.Value.Length>256)throw Denied();
            var value=filter.Value.Trim();
            rows=filter.OperatorType?.ToLowerInvariant() switch
            {
                "contains"=>rows.Where(r=>r.Name.Contains(value)),
                "notcontains"=>rows.Where(r=>!r.Name.Contains(value)),
                "startswith"=>rows.Where(r=>r.Name.StartsWith(value)),
                "endswith"=>rows.Where(r=>r.Name.EndsWith(value)),
                "equals" or "=="=>rows.Where(r=>r.Name==value),
                "notequals" or "!="=>rows.Where(r=>r.Name!=value),
                _=>throw Denied()
            };
        }
        var ordered=(request.SortBy??"").ToLowerInvariant() switch
        {
            "name"=>request.IsDescending?rows.OrderByDescending(r=>r.Name):rows.OrderBy(r=>r.Name),
            "guid"=>request.IsDescending?rows.OrderByDescending(r=>r.GUID):rows.OrderBy(r=>r.GUID),
            "" or "created"=>request.IsDescending?rows.OrderByDescending(r=>r.Created):rows.OrderBy(r=>r.Created),
            _=>throw Denied()
        };
        var count=await rows.CountAsync(ct);
        var data=await ordered.ThenBy(r=>r.GUID).ThenBy(r=>r.ReportKind)
            .Skip((request.PageNumber-1)*request.PageSize).Take(request.PageSize)
            .Select(r=>new ReportWithPaginationDTO{GUID=r.GUID,Name=r.Name,ReportKind=r.ReportKind}).ToListAsync(ct);
        // A revoked role/scope must never receive independently scoped counts or names.
        if(scope.HasValue&&(await independent.TryInventoryScope())!=scope)throw Denied();
        ct.ThrowIfCancellationRequested();
        return new(data,count,request.PageNumber,request.PageSize);
    }
}
