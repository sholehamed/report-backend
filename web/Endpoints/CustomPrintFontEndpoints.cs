using Application.Core.Report_core.Queries;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

namespace Web.Endpoints;

// Separate route group: existing report endpoints and their contracts are untouched.
public sealed class CustomPrintFonts : EndpointGroupBase
{
    public override void Map(WebApplication app)
    {
        var group=app.MapGroup(this);
        group.MapGet("List",CustomPrintFontList).WithName(nameof(CustomPrintFontList))
            .Produces<CustomPrintFontManagementCatalog>(200);
        group.MapPost("Create",CustomPrintFontCreate).WithName(nameof(CustomPrintFontCreate))
            .Accepts<IFormFile>("multipart/form-data").Produces<CustomPrintFontManagementItem>(200);
        group.MapPost("{familyId}/{versionId}/Versions",CustomPrintFontAddVersion)
            .WithName(nameof(CustomPrintFontAddVersion))
            .Accepts<IFormFile>("multipart/form-data").Produces<CustomPrintFontManagementItem>(200);
    }

    public Task<IResult> CustomPrintFontList(HttpContext context,
        [FromServices] IConfiguration configuration,[FromServices] CustomPrintFontService service,
        [FromServices] CustomPrintFontManagement management,CancellationToken ct)
        =>CustomPrintFontHttp.Run(context,configuration,service.Authorize,management.List,ct);

    public Task<IResult> CustomPrintFontCreate(HttpContext context,
        [FromServices] IConfiguration configuration,[FromServices] CustomPrintFontService service,
        [FromServices] CustomPrintFontManagement management,CancellationToken ct)
        =>CustomPrintFontHttp.Run(context,configuration,service.Authorize,
            token=>CustomPrintFontHttp.Upload(context,configuration,management,null,token),ct);

    public Task<IResult> CustomPrintFontAddVersion(HttpContext context,string familyId,string versionId,
        [FromServices] IConfiguration configuration,[FromServices] CustomPrintFontService service,
        [FromServices] CustomPrintFontManagement management,CancellationToken ct)
        =>CustomPrintFontHttp.Run(context,configuration,service.Authorize,
            token=>CustomPrintFontHttp.Upload(context,configuration,management,new PrintFontReference(familyId,versionId),token),ct);
}
