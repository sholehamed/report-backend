

namespace Application.Core.Field_core.Queries;

public record FieldCmbQuery : IRequest<List<FieldCmbDTO>>
{

}

public record FieldCmbDTO : IMapFrom<Field>
{

     [PropConfig("عنوان")]
    public string Title { get; init; }

    [PropConfig("کلید")]
    public Guid GUID { get; init; }



    public void Mapping(Profile profile)
    {
        profile.CreateMap<Field, FieldCmbDTO>().ForMember(x=>x.Title,opt=>opt.MapFrom(x=>x.Name));
    }
}

public class
    FieldCmbQueryHandler : IRequestHandler<FieldCmbQuery,
    List<FieldCmbDTO>>
{
    private FieldService FieldService;
    public FieldCmbQueryHandler(FieldService FieldService)
    {
        this.FieldService = FieldService;
    }

    public async Task<List<FieldCmbDTO>> Handle(FieldCmbQuery request,
        CancellationToken cancellationToken)
    {
        
        return await FieldService.Table.AsNoTracking()
            .ProjectTo<FieldCmbDTO>(FieldService.mapper.ConfigurationProvider).ToListAsync();
    }
}



