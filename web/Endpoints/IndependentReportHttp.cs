using System.Text.Json;
using System.Text.Json.Serialization;
using Application.Common.Exceptions;

namespace Web.Endpoints;

// Only these new routes use this boundary; legacy designer endpoints are unchanged.
public sealed record IndependentReportHttpError(string Message);

public static class IndependentReportHttp
{
    public const int MaxBodyBytes=1_000_000;
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web)
    {
        MaxDepth=64,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow
    };

    private static IResult Invalid()=>Results.BadRequest(new IndependentReportHttpError("درخواست گزارش مستقل معتبر نیست یا در دسترس نیست."));
    private static IResult TooLarge()=>Results.Json(new IndependentReportHttpError("حجم درخواست گزارش بیش از حد مجاز است."),statusCode:413);
    private static IResult Failed()=>Results.Json(new IndependentReportHttpError("عملیات گزارش مستقل ناموفق بود."),statusCode:500);

    public static async Task<IResult> Run<TRequest,TResponse>(HttpContext context,
        Func<TRequest,CancellationToken,Task<TResponse>> work,CancellationToken ct,
        Func<TResponse,IResult>? success=null,int timeoutSeconds=25,
        Func<ServiceExeption,IResult?>? serviceFailure=null)
        where TRequest:class
    {
        context.Response.Headers.CacheControl="no-store";
        try
        {
            using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct,context.RequestAborted);
            budget.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            var token=budget.Token;
            token.ThrowIfCancellationRequested();
            if(context.Request.ContentLength is >MaxBodyBytes)return TooLarge();
            if(!context.Request.HasJsonContentType())
                return Results.Json(new IndependentReportHttpError("قالب درخواست باید JSON باشد."),statusCode:415);
            using var body=new MemoryStream();
            var buffer=new byte[8192];
            while(true)
            {
                var count=await context.Request.Body.ReadAsync(
                    buffer.AsMemory(0,Math.Min(buffer.Length,MaxBodyBytes-(int)body.Length+1)),token);
                if(count==0)break;
                if(body.Length+count>MaxBodyBytes)return TooLarge();
                body.Write(buffer,0,count);
            }
            var request=JsonSerializer.Deserialize<TRequest>(body.GetBuffer().AsSpan(0,(int)body.Length),Json);
            if(request==null)return Invalid();
            token.ThrowIfCancellationRequested();
            // The service owns commit completion: do not convert successful work to a late timeout.
            var response=await work(request,token);
            return success==null?Results.Ok(response):success(response);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested||context.RequestAborted.IsCancellationRequested){throw;}
        catch(OperationCanceledException){return Invalid();}
        catch(JsonException){return Invalid();}
        catch(ServiceExeption ex){return serviceFailure?.Invoke(ex)??Invalid();}
        catch(BadHttpRequestException ex) when(ex.StatusCode==413){return TooLarge();}
        catch(BadHttpRequestException){return Invalid();}
        catch(Exception){return Failed();}
    }
}
