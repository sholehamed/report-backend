
namespace Application.Core.Operator_core.Commands.UpdateOperator;

public record UpdateOperatorCommand : IRequest, IMapFrom<Operator>
{
 
   [PropConfig("عنوان")]
   public string Name { get; init; }
 
   [PropConfig("کد")]
   public int Gkey { get; init; }
 
   [PropConfig("کلید")]
   public Guid GUID { get; init; }

    public void Mapping(Profile profile)
    {
        profile.CreateMap<UpdateOperatorCommand, Operator>();
    }
}

public class UpdateOperatorCommandHandler : IRequestHandler<UpdateOperatorCommand>
{
    private OperatorService OperatorService;

    public UpdateOperatorCommandHandler(OperatorService OperatorService)
    {
        this.OperatorService = OperatorService;
    }

    public async Task Handle(UpdateOperatorCommand request, CancellationToken cancellationToken)
    {
        Operator? OldEntity = await OperatorService.Table
            .FindAsync(request.GUID, cancellationToken);

        Guard.Against.NotFound(request.GUID, OldEntity);
        
        OperatorService.mapper.Map(request, OldEntity);
        
        await OperatorService.SaveChangesAsync(cancellationToken);
    }
}

