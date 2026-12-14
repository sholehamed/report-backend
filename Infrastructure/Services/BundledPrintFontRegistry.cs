using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

// This implementation exposes deployment-provisioned fonts only. Custom fonts
// require a separate authorized, sanitized storage implementation.
public sealed class BundledPrintFontRegistry : IIndependentPrintFontRegistry
{
    private readonly Lazy<PrintFontAsset?> asset;

    public BundledPrintFontRegistry(IConfiguration configuration)
    {
        asset=new Lazy<PrintFontAsset?>(()=>{
            var root=configuration["ReportExport:Pdf:BundleRoot"]??Path.Combine(AppContext.BaseDirectory,"Resources");
            if(!File.Exists(Path.Combine(root,ReportPdfBundle.ManifestName)))return null;
            var bundle=ReportPdfBundle.Load(root);
            return IndependentPrintFontRegistryContract.CreateBuiltIn(
                IndependentPrintFontRegistryContract.DefaultFamily,"وزیرمتن",bundle.Font);
        });
    }

    private static ServiceExeption Denied()=>new("فونت انتخاب‌شده معتبر نیست یا در دسترس نیست.");

    private PrintFontAsset? Get()
    {
        try{return asset.Value;}
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or
            System.Text.Json.JsonException or ArgumentException or NotSupportedException)
        {throw Denied();}
    }

    public IReadOnlyList<PrintFontDescriptor> List()
        =>Get() is { } font?new[]{font.Descriptor}:Array.Empty<PrintFontDescriptor>();

    public PrintFontAsset Default()=>Get()??throw Denied();

    public PrintFontAsset Resolve(PrintFontReference reference)
    {
        if(reference==null)throw Denied();
        var font=Default();
        IndependentPrintFontRegistryContract.RequireMatch(reference,font);
        return font;
    }
}
