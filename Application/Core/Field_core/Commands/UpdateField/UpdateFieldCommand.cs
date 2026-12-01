
namespace Application.Core.Field_core.Commands.UpdateField;

public record UpdateFieldCommand : IRequest, IMapFrom<Field>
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
        profile.CreateMap<UpdateFieldCommand, Field>();
    }
}

public class UpdateFieldCommandHandler : IRequestHandler<UpdateFieldCommand>
{
    private FieldService FieldService;

    public UpdateFieldCommandHandler(FieldService FieldService)
    {
        this.FieldService = FieldService;
    }

    public async Task Handle(UpdateFieldCommand request, CancellationToken cancellationToken)
    {
        Field? OldEntity = await FieldService.Table
            .FindAsync(request.GUID, cancellationToken);

        Guard.Against.NotFound(request.GUID, OldEntity);
        
        FieldService.mapper.Map(request, OldEntity);
        
        await FieldService.SaveChangesAsync(cancellationToken);
    }
}

