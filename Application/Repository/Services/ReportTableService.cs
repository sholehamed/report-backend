
namespace Application.Repository.Services;

public class ReportTableService:BaseRepository<ReportTable>
{
    public ReportTableService(IApplicationDbContext context, IMapper mapper) : base(context, mapper)
    {
    }
}

