

namespace Application.Core.Operator_core.Queries;

public record OperatorFindAllQuery : IRequest<List<OperatorFindAllDTO>>
{

}

public record OperatorFindAllDTO : IMapFrom<Operator>
{

    [PropConfig("عنوان")]
    public string Name { get; init; }

    [PropConfig("کد")]
    public int Gkey { get; init; }

    [PropConfig("کلید")]
    public Guid GUID { get; init; }



    public void Mapping(Profile profile)
    {
        profile.CreateMap<Operator, OperatorFindAllDTO>();
    }
}

public class
    OperatorFindAllQueryHandler : IRequestHandler<OperatorFindAllQuery,
    List<OperatorFindAllDTO>>
{
    private OperatorService OperatorService;
    public OperatorFindAllQueryHandler(OperatorService OperatorService)
    {
        this.OperatorService = OperatorService;
    }

    public async Task<List<OperatorFindAllDTO>> Handle(OperatorFindAllQuery request,
        CancellationToken cancellationToken)
    {
        
        return await OperatorService.Table.AsNoTracking()
            .ProjectTo<OperatorFindAllDTO>(OperatorService.mapper.ConfigurationProvider).ToListAsync();
    }
}



