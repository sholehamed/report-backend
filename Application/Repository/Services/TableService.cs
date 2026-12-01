
namespace Application.Repository.Services;

public class TableService:BaseRepository<Table>
{
    public TableService(IApplicationDbContext context, IMapper mapper) : base(context, mapper)
    {
    }
}

