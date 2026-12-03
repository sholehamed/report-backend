using Application.Core.Report_core.Queries;

namespace Application.Core.Table_core.Commands.UpdateTable;

public record UpdateTableCommand : IRequest, IMapFrom<Table>
{
 
   [PropConfig("دیتا بیس")]
   public Guid SqlDatabaseGUID { get; init; }
 
   [PropConfig("عنوان فارسی")]
   public string Name { get; init; }
 
   [PropConfig("عنوان اصلی")]
   public string EnName { get; init; }
 
   [PropConfig("عنوان کلید")]
   public string KeyName { get; init; }
 
   [PropConfig("اسکیما")]
   public string Schema { get; init; }
 
   [PropConfig("کلید")]
   public Guid GUID { get; init; }
    [PropConfig("دسته بندی")]
    public Guid CategoryGUID { get; set; }
    public bool? EnableSoftDeleteFilter { get; init; }
    public string? SoftDeleteColumn { get; init; }
    public bool? EnableOrgLocationFilter { get; init; }
    public string? OrgLocationColumn { get; init; }
    public bool UpdateSystemFilters { get; init; }
    public List<Application.Core.Table_core.Commands.SourceFieldInput>? Fields { get; init; }
    public void Mapping(Profile profile)
    {
        profile.CreateMap<UpdateTableCommand, Table>().ForMember(x => x.Fields, opt => opt.Ignore())
            .ForMember(x => x.EnableSoftDeleteFilter,opt=>opt.Ignore())
            .ForMember(x => x.SoftDeleteColumn,opt=>opt.Ignore())
            .ForMember(x => x.EnableOrgLocationFilter,opt=>opt.Ignore())
            .ForMember(x => x.OrgLocationColumn,opt=>opt.Ignore());
    }
}

public class UpdateTableCommandHandler : IRequestHandler<UpdateTableCommand>
{
    private TableService TableService;
    private readonly IMediator mediator;

    public UpdateTableCommandHandler(TableService TableService, IMediator mediator)
    {
        this.TableService = TableService;
        this.mediator = mediator;
    }

    public async Task Handle(UpdateTableCommand request, CancellationToken cancellationToken)
    {
        Table? OldEntity = await TableService.Table
            .FindAsync(request.GUID, cancellationToken);

        Guard.Against.NotFound(request.GUID, OldEntity);
        
        await Application.Core.Table_core.Commands.SourceFieldRegistration.ValidateCategory(TableService.db,request.CategoryGUID,cancellationToken);
        var source = await mediator.Send(new Application.Core.Table_core.Queries.InspectSourceQuery(request.SqlDatabaseGUID,request.Schema,request.EnName),cancellationToken);
        if (request.Fields != null && (OldEntity!.SqlDatabaseGUID != request.SqlDatabaseGUID || OldEntity.Schema != request.Schema || OldEntity.EnName != request.EnName))
            throw new Application.Common.Exceptions.ServiceExeption("برای تغییر منبع فیزیکی، یک منبع جدید ثبت کنید تا گزارش‌های موجود آسیب نبینند.");
        var existing = request.Fields == null ? new List<Field>() : await TableService.db.Field.Where(f=>f.TableGUID==request.GUID).ToListAsync(cancellationToken);
        var fields = Application.Core.Table_core.Commands.SourceFieldRegistration.Prepare(request.GUID,source,request.Fields,existing);
        var settings=SourceFilterSettings.ForUpdate(OldEntity!,new(request.EnableSoftDeleteFilter,request.SoftDeleteColumn,request.EnableOrgLocationFilter,request.OrgLocationColumn),request.UpdateSystemFilters);
        // A legacy edit does not clear or rewrite configured columns.
        var normalized=request.UpdateSystemFilters?settings.Normalize(source):settings;
        if(!request.UpdateSystemFilters&&(settings.EnableSoftDeleteFilter==true||settings.EnableOrgLocationFilter==true))settings.Normalize(source);
        TableService.mapper.Map(request, OldEntity);
        normalized.Apply(OldEntity!);
        TableService.db.Field.AddRange(fields);
        
        await TableService.SaveChangesAsync(cancellationToken);
    }
}

