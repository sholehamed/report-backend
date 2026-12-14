using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

// This implementation exposes deployment-provisioned fonts only. Custom fonts
// require a separate authorized, sanitized storage implementation.
public sealed class BundledPrintFontRegistry : IIndependentPrintFontRegistry
{
    private readonly Lazy<PrintFontAsset?> asset;
    private readonly BuiltInPrintFontArchive? archive;

    public BundledPrintFontRegistry(IConfiguration configuration)
    {
        var archiveRoot=configuration["ReportExport:Pdf:FontArchiveRoot"];
        if(!string.IsNullOrWhiteSpace(archiveRoot))archive=new BuiltInPrintFontArchive(archiveRoot);
        asset=new Lazy<PrintFontAsset?>(()=>{
            var root=configuration["ReportExport:Pdf:BundleRoot"]??Path.Combine(AppContext.BaseDirectory,"Resources");
            if(!File.Exists(Path.Combine(root,ReportPdfBundle.ManifestName)))return null;
            var bundle=ReportPdfBundle.Load(root);
            var current=IndependentPrintFontRegistryContract.CreateBuiltIn(
                IndependentPrintFontRegistryContract.DefaultFamily,"وزیرمتن",bundle.Font);
            return archive?.Retain(current,bundle.FontLicenseText)??current;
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
        IndependentPrintFontRegistryContract.Reference(reference.FamilyId,reference.VersionId);
        if(reference.FamilyId!=IndependentPrintFontRegistryContract.DefaultFamily)throw Denied();
        var font=Get();
        if(font?.Descriptor.Reference==reference)return font;
        if(archive==null)throw Denied();
        try{return archive.Resolve(reference);}
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or
            System.Text.Json.JsonException or ArgumentException or NotSupportedException)
        {throw Denied();}
    }
}
