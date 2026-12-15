using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;

namespace Web.Endpoints;

// Dedicated transport boundary. No global request or form limits are changed.
public static class CustomPrintFontHttp
{
    private static IResult Error(int status)=>Results.Json(new IndependentReportHttpError(
        "درخواست مدیریت فونت معتبر نیست یا در دسترس نیست."),statusCode:status);

    public static async Task<IResult> Run<T>(HttpContext context,IConfiguration configuration,
        Func<CancellationToken,Task> authorize,Func<CancellationToken,Task<T>> work,
        CancellationToken ct)
    {
        context.Response.Headers.CacheControl="no-store";
        if(!configuration.GetValue<bool>("ReportExport:Fonts:EnableManagementHttp")||
            !configuration.GetValue<bool>("ReportExport:Fonts:EnableCustomAuthoring"))
            return Error(404);
        if(context.User.Identity?.IsAuthenticated!=true)return Error(401);
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct,context.RequestAborted);
        budget.CancelAfter(TimeSpan.FromSeconds(90));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            try{await authorize(token);}
            catch(ServiceExeption){return Error(403);}
            token.ThrowIfCancellationRequested();
            return Results.Ok(await work(token));
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested||context.RequestAborted.IsCancellationRequested){throw;}
        catch(OperationCanceledException){return Error(400);}
        catch(BadHttpRequestException ex) when(ex.StatusCode is 411 or 413 or 415){return Error(ex.StatusCode);}
        catch(BadHttpRequestException){return Error(400);}
        catch(InvalidDataException){return Error(400);}
        catch(ServiceExeption){return Error(400);}
        catch(Exception){return Error(500);}
    }

    public static async Task<CustomPrintFontManagementItem> Upload(HttpContext context,
        IConfiguration configuration,CustomPrintFontManagement management,PrintFontReference? previous,
        CancellationToken ct)
    {
        // HTTP upload is never permitted through the direct sanitizer path.
        var section=configuration.GetSection("ReportExport:Fonts:Sanitizer");
        if(!section.GetValue<bool>("Enabled")||!section.GetValue<bool>("RequireIsolationLauncher")||
            string.IsNullOrWhiteSpace(section["IsolationLauncherPath"]))
            throw CustomPrintFontContract.Denied();
        if(previous!=null)CustomPrintFontContract.CheckReference(previous);
        var max=section.GetValue("MaxInputBytes",8_000_000);
        if(max is <1024 or >32_000_000)throw CustomPrintFontContract.Denied();
        var total=2L*max+64_000;
        var request=context.Request;
        // Require a known total length; chunked upload is deliberately not supported.
        if(!request.ContentLength.HasValue)throw new BadHttpRequestException("Length required.",411);
        if(request.ContentLength.Value>total)throw new BadHttpRequestException("Request too large.",413);
        if(request.ContentLength.Value<=0)throw CustomPrintFontContract.Denied();
        if(!request.HasFormContentType||request.ContentType?.StartsWith("multipart/form-data;",StringComparison.OrdinalIgnoreCase)!=true)
            throw new BadHttpRequestException("Multipart required.",415);
        var size=context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if(size is {IsReadOnly:false})
            size.MaxRequestBodySize=Math.Min(size.MaxRequestBodySize??total,total);
        var form=await request.ReadFormAsync(new FormOptions{
            MultipartBodyLengthLimit=max,ValueLengthLimit=8192,ValueCountLimit=8,
            KeyLengthLimit=64,MultipartBoundaryLengthLimit=128,
            MultipartHeadersCountLimit=8,MultipartHeadersLengthLimit=8192
        },ct);
        if(form.Count!=3||form.Keys.Any(k=>k is not ("displayName" or "licenseDeclaration" or "confirmsEmbeddingRights"))||
            form["displayName"].Count!=1||form["licenseDeclaration"].Count!=1||
            form["confirmsEmbeddingRights"].Count!=1||
            !bool.TryParse(form["confirmsEmbeddingRights"].ToString(),out var rights)||
            form.Files.Count is <1 or >2||form.Files.Any(f=>f.Name is not ("regular" or "bold")||f.Length<=0||f.Length>max)||
            form.Files.Count(f=>f.Name=="regular")!=1||form.Files.Count(f=>f.Name=="bold")>1)
            throw CustomPrintFontContract.Denied();
        var metadata=CustomPrintFontManagementContract.Validate(new(form["displayName"].ToString(),
            form["licenseDeclaration"].ToString(),rights));
        using var regular=form.Files.Single(f=>f.Name=="regular").OpenReadStream();
        using var bold=form.Files.SingleOrDefault(f=>f.Name=="bold")?.OpenReadStream();
        ct.ThrowIfCancellationRequested();
        return previous==null?await management.Create(metadata,regular,bold,ct):
            await management.AddVersion(previous,metadata,regular,bold,ct);
    }
}
