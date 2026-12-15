using Application.Core.Report_core.Queries;
using Microsoft.AspNetCore.Http.Features;

namespace Web.Endpoints;

// Transport-only reader. Call only after the management authorization and
// isolation preflight. It owns bounded, independent streams, not storage paths.
public sealed class CustomPrintFontMultipart : IDisposable
{
    public CustomPrintFontUploadMetadata Metadata {get;}
    public Stream Regular {get;}
    public Stream? Bold {get;}

    private CustomPrintFontMultipart(CustomPrintFontUploadMetadata metadata,byte[] regular,byte[]? bold)
    {
        Metadata=metadata;
        Regular=new MemoryStream(regular,writable:false);
        Bold=bold==null?null:new MemoryStream(bold,writable:false);
    }

    public void Dispose()
    {
        Regular.Dispose();
        Bold?.Dispose();
    }

    public static async Task<CustomPrintFontMultipart> Read(HttpContext context,int max,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(max is <1024 or >32_000_000)throw CustomPrintFontContract.Denied();
        var total=2L*max+64_000;
        var request=context.Request;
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
        // FormFile streams can share one backing request stream. Copy each
        // sequentially; opening two slices concurrently can invalidate position.
        var regular=await ReadFace(form.Files.Single(f=>f.Name=="regular"),max,ct);
        var boldFile=form.Files.SingleOrDefault(f=>f.Name=="bold");
        var bold=boldFile==null?null:await ReadFace(boldFile,max,ct);
        ct.ThrowIfCancellationRequested();
        return new(metadata,regular,bold);
    }

    private static async Task<byte[]> ReadFace(IFormFile file,int max,CancellationToken ct)
    {
        if(file.Length<=0||file.Length>max)throw CustomPrintFontContract.Denied();
        using var source=file.OpenReadStream();
        var bytes=new byte[(int)file.Length];
        await source.ReadExactlyAsync(bytes,ct);
        if(source.ReadByte()!=-1)throw CustomPrintFontContract.Denied();
        return bytes;
    }
}
