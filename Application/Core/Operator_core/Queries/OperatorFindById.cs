
namespace Application.Core.Operator_core.Queries;

public record OperatorFindByIdQuery(Guid GUID) : IRequest<OperatorFindByIdDTO>;

public record OperatorFindByIdDTO : IMapFrom<Operator>
{
    
    [PropConfig("عنوان")]
    public string Name { get; init; }
    
    [PropConfig("کد")]
    public int Gkey { get; init; }
    
    [PropConfig("کلید")]
    public Guid GUID { get; init; }



    public void Mapping(Profile profile)
    {
        profile.CreateMap<Operator, OperatorFindByIdDTO>();
    }
}

public class
    OperatorFindByIdQueryHandler : IRequestHandler<OperatorFindByIdQuery, OperatorFindByIdDTO>
{
    private OperatorService OperatorService;

    public OperatorFindByIdQueryHandler(OperatorService OperatorService)
    {
        this.OperatorService = OperatorService;
    }

    public async Task<OperatorFindByIdDTO> Handle(OperatorFindByIdQuery request,
        CancellationToken cancellationToken)
    {
        OperatorFindByIdDTO? Data = OperatorService.Table.AsNoTracking().Where(a=>a.GUID==request.GUID)
            .ProjectTo<OperatorFindByIdDTO>(OperatorService.mapper.ConfigurationProvider).FirstOrDefault();
        Guard.Against.NotFound(request.GUID, Data);
        return Data;
    }
}

