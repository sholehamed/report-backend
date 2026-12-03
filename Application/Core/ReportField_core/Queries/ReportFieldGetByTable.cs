namespace Application.Core.ReportField_core.Queries;

public record ReportFieldGetByTableQuery(Guid ReportGUID, Guid? ReportTableGUID)
    : IRequest<List<ReportFieldGetByTableDTO>>
{
}

public record ReportFieldGetByTableDTO : IMapFrom<ReportField>
{
    [PropConfig("فیلد")] public Guid FieldGUID { get; init; }
    [PropConfig("عنوان اصلی")] public string FieldEnName { get; init; }
    [PropConfig("عنوان فارسی")] public string FieldFaName { get; init; }
    [PropConfig("ترتیب نمایش")] public int Gorder { get; init; }

    [PropConfig("نمایش در گزارش")] public bool IsActive { get; init; }

    [PropConfig("کلید")] public Guid GUID { get; init; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<ReportField, ReportFieldGetByTableDTO>()
            .ForMember(dest => dest.FieldFaName, opt => opt.MapFrom(src => src.Field.Name))
            .ForMember(dest => dest.FieldEnName, opt => opt.MapFrom(src => src.Field.EnName));
    }
}

public class
    ReportFieldGetByTableQueryHandler : IRequestHandler<ReportFieldGetByTableQuery,
    List<ReportFieldGetByTableDTO>>
{
    private ReportFieldService ReportFieldService;
    private DapperRepository DapperRepository;
    private readonly Application.Core.Permission_core.ReportFieldPolicy policy;

    public ReportFieldGetByTableQueryHandler(ReportFieldService reportFieldService, DapperRepository dapperRepository, Application.Core.Permission_core.ReportFieldPolicy policy)
    {
        ReportFieldService = reportFieldService;
        DapperRepository = dapperRepository;
        this.policy = policy;
    }

    public async Task<List<ReportFieldGetByTableDTO>> Handle(ReportFieldGetByTableQuery request,
        CancellationToken cancellationToken)
    {
        
     
        
        var rows = await policy.VisibleReportFields(policy.Role).AsNoTracking().Where(a =>
                a.ReportGUID == request.ReportGUID && (!request.ReportTableGUID.HasValue || (request.ReportTableGUID==Guid.Empty ? a.ReportTableGUID==null : a.ReportTableGUID==request.ReportTableGUID)))
            .Include(a=>a.Field).ToListAsync(cancellationToken);
        return rows.Select(a=>new ReportFieldGetByTableDTO{GUID=a.GUID,FieldGUID=a.FieldGUID,FieldFaName=a.Field.Name,FieldEnName=a.Field.EnName,Gorder=a.Gorder,IsActive=a.IsActive}).ToList();
    }
}