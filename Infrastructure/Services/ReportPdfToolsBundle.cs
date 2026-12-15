using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Infrastructure.Services;

public sealed record ReportPdfToolsManifest(int Version,string Runtime,IReadOnlyList<ReportPdfBundleAsset> Files);

// Optional local native-tool payload. Operator must provision trusted binaries,
// licenses and platform dependencies; hashes detect drift, not publisher identity.
public sealed record ReportPdfToolsBundle(string PdfUnite,string PdfInfo)
{
    public const string ManifestName="pdf-tools-bundle.json";
    public const string FolderName="PdfTools";
    private static InvalidDataException Invalid()=>new("Invalid PDF tools bundle.");

    public static ReportPdfToolsBundle Load(string root)
    {
        if(string.IsNullOrWhiteSpace(root)||!Path.IsPathFullyQualified(root))throw Invalid();
        root=Path.GetFullPath(root);
        for(DirectoryInfo? part=new(root);part!=null;part=part.Parent)
        {
            var a=File.GetAttributes(part.FullName);
            if((a&FileAttributes.Directory)==0||(a&FileAttributes.ReparsePoint)!=0)throw Invalid();
        }
        var manifestPath=Path.Combine(root,ManifestName);
        if((File.GetAttributes(manifestPath)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0||
            new FileInfo(manifestPath).Length>1_048_576)throw Invalid();
        var manifest=JsonSerializer.Deserialize<ReportPdfToolsManifest>(File.ReadAllText(manifestPath),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))??throw Invalid();
        var runtime=(OperatingSystem.IsWindows()?"win":OperatingSystem.IsLinux()?"linux":"unsupported")+"-"+
            RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        if(manifest.Version!=1||runtime is not ("win-x64" or "linux-x64")||manifest.Runtime!=runtime||
            manifest.Files==null||manifest.Files.Count is <3 or >1024)throw Invalid();
        var files=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        long total=0;
        foreach(var asset in manifest.Files)
        {
            if(asset==null||string.IsNullOrWhiteSpace(asset.Path)||asset.Path.Contains('\\')||
                asset.Sha256==null||asset.Sha256.Length!=64||!asset.Sha256.All(Uri.IsHexDigit))throw Invalid();
            var parts=asset.Path.Split('/');
            if(parts.Length<2||parts[0]!=FolderName||parts.Any(p=>p.Length==0||p is "." or ".."||
                p.Contains(':')||p.IndexOfAny(Path.GetInvalidFileNameChars())>=0||p.EndsWith('.')||p.EndsWith(' ')))throw Invalid();
            var path=root;
            foreach(var segment in parts)
            {
                path=Path.Combine(path,segment);
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw Invalid();
            }
            if(!files.TryAdd(asset.Path,path))throw Invalid();
            var file=new FileInfo(path);
            if(!file.Exists||file.Length<1||file.Length>1_000_000_000L||file.Length>2_000_000_000L-total)throw Invalid();
            total+=file.Length;
            using var stream=File.OpenRead(path);
            if(!Convert.ToHexString(SHA256.HashData(stream)).Equals(asset.Sha256,StringComparison.OrdinalIgnoreCase))throw Invalid();
        }
        // Reject unlisted files, including injected adjacent libraries. Traverse
        // explicitly so linked directories are rejected before descent.
        var pending=new Stack<string>();
        pending.Push(Path.Combine(root,FolderName));
        int seen=0,entries=0;
        while(pending.Count>0)
        {
            foreach(var path in Directory.EnumerateFileSystemEntries(pending.Pop()))
            {
                if(++entries>4096)throw Invalid();
                var a=File.GetAttributes(path);
                if((a&FileAttributes.ReparsePoint)!=0)throw Invalid();
                if((a&FileAttributes.Directory)!=0){pending.Push(path);continue;}
                var relative=Path.GetRelativePath(root,path).Replace('\\','/');
                if(!files.TryGetValue(relative,out var expected)||!string.Equals(expected,path,StringComparison.Ordinal))throw Invalid();
                seen++;
            }
        }
        if(seen!=files.Count||!files.ContainsKey(FolderName+"/LICENSES.txt"))throw Invalid();
        string Tool(string name)
        {
            var key=FolderName+"/bin/"+name+(OperatingSystem.IsWindows()?".exe":"");
            if(!files.TryGetValue(key,out var path)||Path.GetFileName(path)!=Path.GetFileName(key))throw Invalid();
            if(OperatingSystem.IsLinux()&&(File.GetUnixFileMode(path)&
                (UnixFileMode.UserExecute|UnixFileMode.GroupExecute|UnixFileMode.OtherExecute))==0)throw Invalid();
            return path;
        }
        return new(Tool("pdfunite"),Tool("pdfinfo"));
    }
}
