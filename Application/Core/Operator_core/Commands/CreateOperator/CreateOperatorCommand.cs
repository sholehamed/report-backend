
namespace Application.Core.Operator_core.Commands.CreateOperator;

public record CreateOperatorCommand : IRequest<Guid>, IMapFrom<Operator>
{
     
   [PropConfig("عنوان")]
   public string Name { get; init; }
    
   [PropConfig("کد")]
   public int Gkey { get; init; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<CreateOperatorCommand, Operator>();
    }
}

public class CreateOperatorCommandHandler : IRequestHandler<CreateOperatorCommand, Guid>
{
    private OperatorService OperatorService;
    public CreateOperatorCommandHandler(OperatorService  OperatorService)
    {
        this.OperatorService  = OperatorService;
    }

    public async Task<Guid> Handle(CreateOperatorCommand request, CancellationToken cancellationToken)
    {
        Operator entity = OperatorService.mapper.Map<Operator>(request);

        OperatorService.Table.Add(entity);

        await OperatorService.SaveChangesAsync(cancellationToken);

        return entity.GUID;
    }
}


