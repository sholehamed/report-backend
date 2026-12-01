
namespace Application.Core.Field_core.Commands.CreateField;

public record CreateFieldCommand : IRequest<Guid>, IMapFrom<Field>
{
     
   [PropConfig("جدول")]
   public Guid TableGUID { get; init; }
    
   [PropConfig("عنوان فارسی")]
   public string Name { get; init; }
    
   [PropConfig("عنوان اصلی")]
   public string EnName { get; init; }
    
   [PropConfig("نوع فیلد")]
   public string FieldType { get; init; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<CreateFieldCommand, Field>();
    }
}

public class CreateFieldCommandHandler : IRequestHandler<CreateFieldCommand, Guid>
{
    private FieldService FieldService;
    public CreateFieldCommandHandler(FieldService  FieldService)
    {
        this.FieldService  = FieldService;
    }

    public async Task<Guid> Handle(CreateFieldCommand request, CancellationToken cancellationToken)
    {
        Field entity = FieldService.mapper.Map<Field>(request);

        FieldService.Table.Add(entity);

        await FieldService.SaveChangesAsync(cancellationToken);

        return entity.GUID;
    }
}


