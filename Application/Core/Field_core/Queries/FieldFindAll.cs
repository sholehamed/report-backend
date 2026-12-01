

namespace Application.Core.Field_core.Queries;

public record FieldFindAllQuery : IRequest<List<FieldFindAllDTO>>
{

}

public record FieldFindAllDTO : IMapFrom<Field>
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
        profile.CreateMap<Field, FieldFindAllDTO>();
    }
}

public class
    FieldFindAllQueryHandler : IRequestHandler<FieldFindAllQuery,
    List<FieldFindAllDTO>>
{
    private FieldService FieldService;
    public FieldFindAllQueryHandler(FieldService FieldService)
    {
        this.FieldService = FieldService;
    }

    public async Task<List<FieldFindAllDTO>> Handle(FieldFindAllQuery request,
        CancellationToken cancellationToken)
    {
        
        return await FieldService.Table.AsNoTracking()
            .ProjectTo<FieldFindAllDTO>(FieldService.mapper.ConfigurationProvider).ToListAsync();
    }
}



