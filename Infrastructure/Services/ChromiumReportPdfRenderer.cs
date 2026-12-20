using System.Text;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Playwright;

namespace Infrastructure.Services;

// A singleton owns one browser. Each render uses a fresh non-persistent context.
// No queue or HTTP exposure in this increment; busy slots are rejected explicitly.
public sealed class ChromiumReportPdfRenderer : IIndependentReportPdfRenderer,IAsyncDisposable
{
    private readonly IConfiguration configuration;
    private readonly SemaphoreSlim slots;
    private readonly SemaphoreSlim launchGate=new(1,1);
    private readonly int timeoutSeconds;
    private readonly long maxPdfBytes;
    private readonly string? configuredExecutable;
    private readonly string bundleRoot;
    private readonly Lazy<ReportPdfBundle?> bundle;
    private readonly bool sandbox;
    private readonly bool development;
    private IPlaywright? playwright;
    private IBrowser? browser;
    private bool disposed;

    public ChromiumReportPdfRenderer(IConfiguration configuration,IHostEnvironment? environment=null)
    {
        this.configuration=configuration;
        var section=configuration.GetSection("ReportExport:Pdf");
        var concurrency=section.GetValue("MaxConcurrentRenders",2);
        timeoutSeconds=section.GetValue("RenderTimeoutSeconds",180);
        maxPdfBytes=section.GetValue("MaxPdfBytes",128_000_000L);
        configuredExecutable=section["ExecutablePath"];
        development=environment?.IsDevelopment()==true;
        bundleRoot=section["BundleRoot"]??Path.Combine(AppContext.BaseDirectory,"Resources");
        bundle=new Lazy<ReportPdfBundle?>(()=>File.Exists(Path.Combine(bundleRoot,ReportPdfBundle.ManifestName))
            ?ReportPdfBundle.Load(bundleRoot):null);
        sandbox=section.GetValue("ChromiumSandbox",true);
        if(concurrency is <1 or >16||timeoutSeconds is <1 or >3600||maxPdfBytes is <1024 or >1_000_000_000)
            throw new InvalidOperationException("Invalid ReportExport:Pdf resource settings.");
        slots=new(concurrency,concurrency);
    }

    private static ServiceExeption Unavailable()=>ReportPdfFailure.RenderFailed();

    // Development on Windows can use a machine-installed browser without a
    // download. Explicit settings and validated bundles always take precedence.
    private static string? DevelopmentBrowser()
    {
        if(!OperatingSystem.IsWindows())return null;
        foreach(var folder in new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86})
        {
            var root=Environment.GetFolderPath(folder);
            if(!Path.IsPathFullyQualified(root))continue;
            foreach(var relative in new[]{@"Google\Chrome\Application\chrome.exe",@"Microsoft\Edge\Application\msedge.exe"})
            {
                var path=Path.Combine(root,relative);
                if(File.Exists(path))return path;
            }
        }
        return null;
    }
    private static ServiceExeption Busy()=>new("ظرفیت تولید PDF تکمیل است. درخواست را مجدداً ارسال کنید.");

    public Task<byte[]> RenderAsync(IndependentPdfDocument document,CancellationToken ct=default)
        =>RenderCoreAsync(document,null,ct);

    public Task<byte[]> RenderWithFontAsync(IndependentPdfDocument document,IndependentPrintFont font,CancellationToken ct=default)
        =>RenderCoreAsync(document,font??throw Unavailable(),ct);

    private async Task<byte[]> RenderCoreAsync(IndependentPdfDocument document,IndependentPrintFont? selectedFont,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(disposed,this);
        if(!configuration.GetValue<bool>("ReportExport:Pdf:Enabled"))throw Unavailable();
        _=IndependentPrintSettingsContract.Resolve(document.PrintSettings);
        if(document.PrintSettings?.Font!=null&&selectedFont==null)throw Unavailable();
        ReportPdfBundle? assets;
        try{assets=bundle.Value;}
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or NotSupportedException)
        {throw ReportPdfFailure.BrowserUnavailable();}
        var executable=string.IsNullOrWhiteSpace(configuredExecutable)?assets?.Executable??(development?DevelopmentBrowser():null):configuredExecutable;
        if(string.IsNullOrWhiteSpace(executable)||!Path.IsPathFullyQualified(executable)||!File.Exists(executable))throw ReportPdfFailure.BrowserUnavailable();
        if(!await slots.WaitAsync(0,ct))throw Busy();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var token=budget.Token;
        IBrowserContext? context=null;
        Task<byte[]>? printing=null;
        Task? loading=null;
        try
        {
            token.ThrowIfCancellationRequested();
            using var html=new StringWriter();
            var font=selectedFont??assets?.Font;
            IndependentReportPrintHtml.Write(document,html,token,font);
            var active=await GetBrowser(executable,token);
            // Do not abandon context creation on cancellation: always acquire ownership
            // and close it in finally, even when cancellation arrives during creation.
            context=await active.NewContextAsync(new(){
                JavaScriptEnabled=false,Offline=true,AcceptDownloads=false,
                ServiceWorkers=ServiceWorkerPolicy.Block
            });
            token.ThrowIfCancellationRequested();
            await context.RouteAsync("**/*",route=>route.AbortAsync());
            var page=await context.NewPageAsync();
            token.ThrowIfCancellationRequested();
            page.SetDefaultTimeout(timeoutSeconds*1000);
            loading=page.SetContentAsync(html.ToString(),new(){
                WaitUntil=WaitUntilState.Load,Timeout=timeoutSeconds*1000
            });
            await loading.WaitAsync(token);
            if(font!=null)
            {
                var fontsReady=await page.EvaluateAsync<bool>("async () => { const regular = await document.fonts.load('400 12px ReportBundled', 'سلام'); const bold = await document.fonts.load('700 12px ReportBundled', 'سلام'); await document.fonts.ready; return regular.length > 0 && bold.length > 0 && regular.every(f => f.status === 'loaded') && bold.every(f => f.status === 'loaded'); }").WaitAsync(token);
                if(!fontsReady)throw Unavailable();
            }
            printing=page.PdfAsync(new(){
                PreferCSSPageSize=true,PrintBackground=true,DisplayHeaderFooter=false
            });
            var bytes=await printing.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if(!configuration.GetValue<bool>("ReportExport:Pdf:Enabled")||
                bytes.LongLength>maxPdfBytes||bytes.Length<5||!bytes.AsSpan(0,5).SequenceEqual("%PDF-"u8))
                throw Unavailable();
            return bytes;
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Unavailable();}
        catch(PlaywrightException){ct.ThrowIfCancellationRequested();throw Unavailable();}
        finally
        {
            try
            {
                if(context!=null)
                {
                    try{await context.CloseAsync();}catch(PlaywrightException){/* Browser disconnected. */}
                }
                // Closing the context terminates in-flight protocol operations. Observe
                // their completion before releasing the slot; do not leave orphan renders.
                if(loading!=null)try{await loading;}catch(PlaywrightException){}catch(OperationCanceledException){}
                if(printing!=null)try{await printing;}catch(PlaywrightException){}catch(OperationCanceledException){}
            }
            finally{slots.Release();}
        }
    }

    private async Task<IBrowser> GetBrowser(string executable,CancellationToken ct)
    {
        await launchGate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            if(browser?.IsConnected==true)return browser;
            if(browser!=null)
            {
                try{await browser.CloseAsync();}catch(PlaywrightException){}
                browser=null;
            }
            playwright??=await Playwright.CreateAsync();
            ct.ThrowIfCancellationRequested();
            browser=await playwright.Chromium.LaunchAsync(new(){
                Headless=true,ExecutablePath=executable,ChromiumSandbox=sandbox,
                Timeout=Math.Min(timeoutSeconds*1000,30_000)
            });
            ct.ThrowIfCancellationRequested();
            return browser;
        }
        finally{launchGate.Release();}
    }

    // DI disposes the singleton after host shutdown/draining active requests.
    public async ValueTask DisposeAsync()
    {
        await launchGate.WaitAsync();
        try
        {
            if(disposed)return;
            disposed=true;
            try{if(browser!=null)await browser.CloseAsync();}
            finally{playwright?.Dispose();browser=null;playwright=null;}
        }
        finally{launchGate.Release();}
    }
}
