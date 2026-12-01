
namespace Application.Repository.Services;

public class OperatorService:BaseRepository<Operator>
{
    public OperatorService(IApplicationDbContext context, IMapper mapper) : base(context, mapper)
    {
    }
}

