
namespace Application.Repository.Services;

public class ConditionGroupService:BaseRepository<ConditionGroup>
{
    public ConditionGroupService(IApplicationDbContext context, IMapper mapper) : base(context, mapper)
    {
    }
}

