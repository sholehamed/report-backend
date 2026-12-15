using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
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
        using var upload=await CustomPrintFontMultipart.Read(context,max,ct);
        ct.ThrowIfCancellationRequested();
        return previous==null?await management.Create(upload.Metadata,upload.Regular,upload.Bold,ct):
            await management.AddVersion(previous,upload.Metadata,upload.Regular,upload.Bold,ct);
    }
}
