
namespace Application.Core.Field_core.Queries;

public record FieldFindByIdQuery(Guid GUID) : IRequest<FieldFindByIdDTO>;

public record FieldFindByIdDTO : IMapFrom<Field>
{
    
    [PropConfig("جدول")]
    public Guid TableGUID { get; init; }
    
    [PropConfig("عنوان فارسی")]
    public string Name { get; init; }
    
    [PropConfig("عنوان اصلی")]
    public string EnName { get; init; }
    
    [PropConfig("نوع فیلد")]
    public string FieldType { get; init; }
    
    [PropConfig("کلید")]
    public Guid GUID { get; init; }



    public void Mapping(Profile profile)
    {
        profile.CreateMap<Field, FieldFindByIdDTO>();
    }
}

public class
    FieldFindByIdQueryHandler : IRequestHandler<FieldFindByIdQuery, FieldFindByIdDTO>
{
    private FieldService FieldService;

    public FieldFindByIdQueryHandler(FieldService FieldService)
    {
        this.FieldService = FieldService;
    }

    public async Task<FieldFindByIdDTO> Handle(FieldFindByIdQuery request,
        CancellationToken cancellationToken)
    {
        FieldFindByIdDTO? Data = FieldService.Table.AsNoTracking().Where(a=>a.GUID==request.GUID)
            .ProjectTo<FieldFindByIdDTO>(FieldService.mapper.ConfigurationProvider).FirstOrDefault();
        Guard.Against.NotFound(request.GUID, Data);
        return Data;
    }
}

