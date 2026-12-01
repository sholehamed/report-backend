
namespace Application.Repository.Services;

public class ReportCategoryService:BaseRepository<ReportCategory>
{
    public ReportCategoryService(IApplicationDbContext context, IMapper mapper) : base(context, mapper)
    {
    }
}

