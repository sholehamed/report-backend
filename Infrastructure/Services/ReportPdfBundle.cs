using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Application.Core.Report_core.Queries;

namespace Infrastructure.Services;

public sealed record ReportPdfBundleAsset(string Path,string Sha256);
public sealed record ReportPdfBundleManifest(int Version,string Runtime,
    ReportPdfBundleAsset Browser,ReportPdfBundleAsset Regular,ReportPdfBundleAsset Bold,ReportPdfBundleAsset FontLicense);
public sealed record ReportPdfBundle(string Executable,IndependentPrintFont Font)
{
    public const string ManifestName="pdf-bundle.json";
    public string FontLicenseText {get;init;}="";

    public static ReportPdfBundle Load(string root)
    {
        if(!System.IO.Path.IsPathFullyQualified(root))throw new InvalidDataException("PDF bundle root must be absolute.");
        var manifestPath=System.IO.Path.Combine(root,ManifestName);
        if(new FileInfo(manifestPath).Length>16_384)throw new InvalidDataException("Invalid PDF bundle manifest.");
        var manifest=JsonSerializer.Deserialize<ReportPdfBundleManifest>(File.ReadAllText(manifestPath),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))??throw new InvalidDataException("Missing PDF bundle manifest.");
        var runtime=(OperatingSystem.IsWindows()?"win":OperatingSystem.IsLinux()?"linux":"unsupported")+"-"+
            RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        if(manifest.Version!=1||manifest.Runtime!=runtime)throw new InvalidDataException("Wrong PDF bundle platform.");
        var browser=Verify(root,manifest.Browser,"Browsers",1_000_000_000L);
        if(System.IO.Path.GetFileName(browser)!=(OperatingSystem.IsWindows()?"chrome.exe":"chrome"))
            throw new InvalidDataException("Unexpected Chromium executable.");
        if(OperatingSystem.IsLinux()&&(File.GetUnixFileMode(browser)&
            (UnixFileMode.UserExecute|UnixFileMode.GroupExecute|UnixFileMode.OtherExecute))==0)
            throw new InvalidDataException("Chromium is not executable.");
        var regular=Verify(root,manifest.Regular,"Fonts",8_000_000);
        var bold=Verify(root,manifest.Bold,"Fonts",8_000_000);
        var license=Verify(root,manifest.FontLicense,"Fonts",1_000_000);
        return new(browser,new IndependentPrintFont(File.ReadAllBytes(regular),File.ReadAllBytes(bold)))
            {FontLicenseText=File.ReadAllText(license)};
    }

    private static string Verify(string root,ReportPdfBundleAsset? asset,string folder,long maxBytes)
    {
        if(asset==null||string.IsNullOrWhiteSpace(asset.Path)||asset.Path.Contains('\\')||
            asset.Sha256==null||asset.Sha256.Length!=64||!asset.Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Invalid PDF bundle asset metadata.");
        var segments=asset.Path.Split('/');
        if(segments.Length<2||segments[0]!=folder||segments.Any(s=>s.Length==0||s is "." or ".."||
            s.Contains(':')||s.IndexOfAny(System.IO.Path.GetInvalidFileNameChars())>=0))
            throw new InvalidDataException("Invalid PDF bundle asset path.");
        var path=root;
        foreach(var segment in segments)
        {
            path=System.IO.Path.Combine(path,segment);
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("Linked PDF bundle assets are not supported.");
        }
        var info=new FileInfo(path);
        if(!info.Exists||info.Length<1||info.Length>maxBytes)throw new InvalidDataException("Invalid PDF bundle asset length.");
        using var stream=File.OpenRead(path);
        if(!Convert.ToHexString(SHA256.HashData(stream)).Equals(asset.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("PDF bundle asset checksum mismatch.");
        return path;
    }
}
