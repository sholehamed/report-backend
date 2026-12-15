using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Infrastructure.Services;

public sealed record FontSanitizerBundleFile(string Name,string Sha256);
public sealed record FontSanitizerBundleManifest(int Version,string Runtime,string Executable,
    IReadOnlyList<FontSanitizerBundleFile> Files);

// Trusted deployment assets only. Integrity checks do not replace authenticated
// release distribution, read-only ACLs or operating-system process isolation.
public static class FontSanitizerBundle
{
    public const string ManifestName="ots-bundle.json";
    public static string Load(string root)
    {
        if(string.IsNullOrWhiteSpace(root)||!Path.IsPathFullyQualified(root))
            throw new InvalidDataException("Font sanitizer bundle root must be absolute.");
        root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0||!Directory.Exists(root))
            throw new InvalidDataException("Invalid font sanitizer bundle root.");
        var manifestPath=Path.Combine(root,ManifestName);
        CheckFile(manifestPath,64_000);
        var manifest=JsonSerializer.Deserialize<FontSanitizerBundleManifest>(File.ReadAllText(manifestPath),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))??throw new InvalidDataException("Missing sanitizer manifest.");
        var runtime=(OperatingSystem.IsWindows()?"win":OperatingSystem.IsLinux()?"linux":"unsupported")+"-"+
            RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        var exe=OperatingSystem.IsWindows()?"ots-sanitize.exe":"ots-sanitize";
        if(runtime is not ("win-x64" or "linux-x64")||manifest.Version!=1||manifest.Runtime!=runtime||
            manifest.Executable!=exe||manifest.Files==null||manifest.Files.Count is <2 or >128)
            throw new InvalidDataException("Invalid font sanitizer bundle manifest.");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total=0;
        foreach(var file in manifest.Files)
        {
            if(file==null||string.IsNullOrEmpty(file.Name)||file.Name.Length>128||
                file.Name.Any(c=>!(char.IsAsciiLetterOrDigit(c)||c is '.' or '_' or '-'))||
                file.Name is "." or ".."||file.Name.StartsWith('.')||file.Name.EndsWith('.')||
                file.Name.Equals(ManifestName,StringComparison.OrdinalIgnoreCase)||!names.Add(file.Name)||
                file.Sha256==null||file.Sha256.Length!=64||!file.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("Invalid sanitizer asset metadata.");
            var path=Path.Combine(root,file.Name);
            total+=CheckFile(path,128_000_000);
            if(total>512_000_000)throw new InvalidDataException("Font sanitizer bundle too large.");
            using var stream=File.OpenRead(path);
            if(!Convert.ToHexString(SHA256.HashData(stream)).Equals(file.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Font sanitizer asset checksum mismatch.");
        }
        if(!manifest.Files.Any(f=>f.Name==exe)||!manifest.Files.Any(f=>f.Name=="LICENSE.txt")||
            Directory.EnumerateFileSystemEntries(root).Any(p=>Path.GetFileName(p)!=ManifestName&&!names.Contains(Path.GetFileName(p))))
            throw new InvalidDataException("Incomplete or unexpected sanitizer bundle assets.");
        var executable=Path.Combine(root,exe);
        if(OperatingSystem.IsLinux()&&(File.GetUnixFileMode(executable)&
            (UnixFileMode.UserExecute|UnixFileMode.GroupExecute|UnixFileMode.OtherExecute))==0)
            throw new InvalidDataException("Font sanitizer is not executable.");
        return executable;
    }

    private static long CheckFile(string path,long max)
    {
        if((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
            throw new InvalidDataException("Invalid font sanitizer file.");
        var length=new FileInfo(path).Length;
        if(length<1||length>max)throw new InvalidDataException("Invalid font sanitizer file length.");
        return length;
    }
}
