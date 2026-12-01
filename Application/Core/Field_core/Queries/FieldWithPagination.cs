
using Application.Common.Models;

namespace Application.Core.Field_core.Queries;

public record FieldWithPaginationQuery : PageFilter<Field, FieldWithPaginationDTO>
{
    public Guid TableGUID { get; set; }

}

public record FieldWithPaginationDTO : IMapFrom<Field>
{

    [PropConfig("جدول")]
    public string TableName { get; init; }

    [PropConfig("عنوان فارسی")]
    public string Name { get; init; }

    [PropConfig("عنوان اصلی")]
    public string EnName { get; init; }

    [PropConfig("نوع فیلد")]
    public string FieldType { get; init; }

    [PropConfig("کلید")]
    public Guid GUID { get; init; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<Field, FieldWithPaginationDTO>().ForMember(x=>x.TableName,opt=>opt.MapFrom(x=>x.Table.Name))
;
    }
}

public class
    FieldWithPaginationQueryHandler : IRequestHandler<FieldWithPaginationQuery,
    PaginatedList<FieldWithPaginationDTO>>
{
    private FieldService FieldService;
    public FieldWithPaginationQueryHandler(FieldService FieldService)
    {
        this.FieldService = FieldService;
    }

    public async Task<PaginatedList<FieldWithPaginationDTO>> Handle(FieldWithPaginationQuery request,
        CancellationToken cancellationToken)
    {
        IQueryable<Field> queryable = FieldService.Table.Where(x=>x.TableGUID==request.TableGUID);
        return await request.ToPaging( queryable,FieldService.mapper);
    }
}

