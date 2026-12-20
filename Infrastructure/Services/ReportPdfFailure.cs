using Application.Common.Exceptions;

namespace Infrastructure.Services;

// A fixed allowlist of public runtime messages. Do not return an arbitrary
// service exception, native tool output, filesystem path or report data.
public static class ReportPdfFailure
{
    private const int BrowserCode=59001,ToolsCode=59002,RenderCode=59003,AssemblyCode=59004,LimitCode=59005;
    public static ServiceExeption BrowserUnavailable()=>Create(BrowserCode);
    public static ServiceExeption ToolsUnavailable()=>Create(ToolsCode);
    public static ServiceExeption RenderFailed()=>Create(RenderCode);
    public static ServiceExeption AssemblyFailed()=>Create(AssemblyCode);
    public static ServiceExeption ManagedLimit()=>Create(LimitCode);

    private static ServiceExeption Create(int code)=>new(Message(code)!,code);
    public static string? PublicMessage(ServiceExeption error)=>Message(error.ErrorCode);
    private static string? Message(int code)=>code switch
    {
        BrowserCode=>"مرورگر تولید PDF روی سرور نصب نشده یا مسیر آن معتبر نیست. تنظیم ReportExport:Pdf:ExecutablePath را بررسی کنید.",
        ToolsCode=>"ابزارهای ادغام PDF روی سرور معتبر یا در دسترس نیستند. مسیرهای pdfinfo و pdfunite را بررسی کنید.",
        RenderCode=>"موتور تولید PDF در دسترس نیست یا از بودجه پردازش عبور کرده است.",
        AssemblyCode=>"ادغام صفحات PDF ناموفق بود.",
        LimitCode=>"حجم یا تعداد صفحات PDF از ظرفیت ادغام داخلی بیشتر است. برای گزارش حجیم ابزارهای pdfinfo و pdfunite را تنظیم کنید.",
        _=>null
    };
}
