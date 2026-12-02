
namespace Application.Core.TableRelation_core.Commands.UpdateTableRelation;

public record UpdateTableRelationCommand : IRequest, IMapFrom<TableRelation>
{
 
   [PropConfig("جدول مبدا")]
   public Guid SrcTableGUID { get; init; }
 
   [PropConfig("جدول پدر")]
   public Guid DestTableGUID { get; init; }
 
   [PropConfig("عنوان ستون مبدا")]
   public string SrcKey { get; init; }
 
   [PropConfig("عنوان ستون مقصد")]
   public string DestKey { get; init; }
 
   [PropConfig("کلید")]
   public Guid GUID { get; init; }

    public void Mapping(Profile profile)
    {
        profile.CreateMap<UpdateTableRelationCommand, TableRelation>();
    }
}

public class UpdateTableRelationCommandHandler : IRequestHandler<UpdateTableRelationCommand>
{
    private TableRelationService TableRelationService;

    public UpdateTableRelationCommandHandler(TableRelationService TableRelationService)
    {
        this.TableRelationService = TableRelationService;
    }

    public async Task Handle(UpdateTableRelationCommand request, CancellationToken cancellationToken)
    {
        await TableRelationService.ValidateKeys(request.SrcTableGUID,request.DestTableGUID,request.SrcKey,request.DestKey,cancellationToken,request.GUID);
        TableRelation? OldEntity = await TableRelationService.Table
            .FindAsync(request.GUID, cancellationToken);

        Guard.Against.NotFound(request.GUID, OldEntity);
        
        TableRelationService.mapper.Map(request, OldEntity);
        
        await TableRelationService.SaveChangesAsync(cancellationToken);
    }
}

