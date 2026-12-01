
namespace Application.Core.ReportTable_core.Commands.ReportTableUpdateParentTableAlias;

public record ReportTableUpdateParentTableAliasCommand : IRequest, IMapFrom<ReportTable>
{
 
    [PropConfig("نام جدول پدر در کوری")]
    public string ParentTableAlias { get; init; }
 
   [PropConfig("کلید")]
   public Guid GUID { get; init; }

    public void Mapping(Profile profile)
    {
        profile.CreateMap<ReportTableUpdateParentTableAliasCommand, ReportTable>();
    }
}

public class ReportTableUpdateParentTableAliasCommandHandler : IRequestHandler<ReportTableUpdateParentTableAliasCommand>
{
    private ReportTableService ReportTableService;

    public ReportTableUpdateParentTableAliasCommandHandler(ReportTableService ReportTableService)
    {
        this.ReportTableService = ReportTableService;
    }

    public async Task Handle(ReportTableUpdateParentTableAliasCommand request, CancellationToken cancellationToken)
    {
        ReportTable? OldEntity = await ReportTableService.Table
            .FindAsync(request.GUID, cancellationToken);

        Guard.Against.NotFound(request.GUID, OldEntity);
        
        ReportTableService.mapper.Map(request, OldEntity);
        
        await ReportTableService.SaveChangesAsync(cancellationToken);
    }
}

