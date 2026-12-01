

namespace Application.Core.ReportField_core.Queries;

public record ReportFieldFindAllQuery : IRequest<List<ReportFieldFindAllDTO>>
{

}

public record ReportFieldFindAllDTO : IMapFrom<ReportField>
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
        profile.CreateMap<ReportField, ReportFieldFindAllDTO>();
    }
}

public class
    ReportFieldFindAllQueryHandler : IRequestHandler<ReportFieldFindAllQuery,
    List<ReportFieldFindAllDTO>>
{
    private ReportFieldService ReportFieldService;
    public ReportFieldFindAllQueryHandler(ReportFieldService ReportFieldService)
    {
        this.ReportFieldService = ReportFieldService;
    }

    public async Task<List<ReportFieldFindAllDTO>> Handle(ReportFieldFindAllQuery request,
        CancellationToken cancellationToken)
    {
        
        return await ReportFieldService.Table.AsNoTracking()
            .ProjectTo<ReportFieldFindAllDTO>(ReportFieldService.mapper.ConfigurationProvider).ToListAsync();
    }
}



