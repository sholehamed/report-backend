
namespace Application.Core.ReportField_core.Queries;

public record ReportFieldFindByIdQuery(Guid GUID) : IRequest<ReportFieldFindByIdDTO>;

public record ReportFieldFindByIdDTO : IMapFrom<ReportField>
{
    
    [PropConfig("گزارش")]
    public Guid ReportGUID { get; init; }
    
    [PropConfig("گزارش")]
    public Guid? ReportTableGUID { get; init; }
    
    [PropConfig("فیلد")]
    public Guid FieldGUID { get; init; }
    
    [PropConfig("ترتیب نمایش")]
    public int Gorder { get; init; }
    
    [PropConfig("نمایش در گزارش")]
    public bool IsActive { get; init; }
    
    [PropConfig("کلید")]
    public Guid GUID { get; init; }



    public void Mapping(Profile profile)
    {
        profile.CreateMap<ReportField, ReportFieldFindByIdDTO>();
    }
}

public class
    ReportFieldFindByIdQueryHandler : IRequestHandler<ReportFieldFindByIdQuery, ReportFieldFindByIdDTO>
{
    private ReportFieldService ReportFieldService;

    public ReportFieldFindByIdQueryHandler(ReportFieldService ReportFieldService)
    {
        this.ReportFieldService = ReportFieldService;
    }

    public async Task<ReportFieldFindByIdDTO> Handle(ReportFieldFindByIdQuery request,
        CancellationToken cancellationToken)
    {
        ReportFieldFindByIdDTO? Data = ReportFieldService.Table.AsNoTracking().Where(a=>a.GUID==request.GUID)
            .ProjectTo<ReportFieldFindByIdDTO>(ReportFieldService.mapper.ConfigurationProvider).FirstOrDefault();
        Guard.Against.NotFound(request.GUID, Data);
        return Data;
    }
}

