
namespace Application.Repository.Services;

public class FieldService:BaseRepository<Field>
{
    public FieldService(IApplicationDbContext context, IMapper mapper) : base(context, mapper)
    {
    }
}

