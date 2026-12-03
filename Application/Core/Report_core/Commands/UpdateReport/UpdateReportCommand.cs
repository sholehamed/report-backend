
using Application.Common.Exceptions;
using Application.Core.Permission_core;

namespace Application.Core.Report_core.Commands.UpdateReport;

public record UpdateReportCommand : IRequest, IMapFrom<Report>
{
 
   [PropConfig("عنوان")]
   public string Name { get; init; }
 
   [PropConfig("کلید")]
   public Guid GUID { get; init; }

    public void Mapping(Profile profile)
    {
        profile.CreateMap<UpdateReportCommand, Report>();
    }
}

public class UpdateReportCommandHandler : IRequestHandler<UpdateReportCommand>
{
    private ReportService ReportService;
    private readonly ReportFieldPolicy policy;

    public UpdateReportCommandHandler(ReportService ReportService,ReportFieldPolicy policy)
    {
        this.ReportService = ReportService;
        this.policy=policy;
    }

    public static string NormalizeName(string? name)
    {
        var value=name?.Trim();
        if(string.IsNullOrWhiteSpace(value)||value.Length>256)throw new ServiceExeption("عنوان گزارش باید بین ۱ تا ۲۵۶ کاراکتر باشد.");
        return value;
    }

    public async Task Handle(UpdateReportCommand request, CancellationToken cancellationToken)
    {
        Report? OldEntity = await ReportService.Table
            .FindAsync(request.GUID, cancellationToken);

        Guard.Against.NotFound(request.GUID, OldEntity);
        
        await policy.RequireSource(OldEntity.TargetTableGUID,cancellationToken);
        OldEntity.Name=NormalizeName(request.Name);
        
        await ReportService.SaveChangesAsync(cancellationToken);
    }
}

