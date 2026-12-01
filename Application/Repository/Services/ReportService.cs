
namespace Application.Repository.Services;

public class ReportService:BaseRepository<Report>
{
    public ReportService(IApplicationDbContext context, IMapper mapper) : base(context, mapper)
    {
    }
}

