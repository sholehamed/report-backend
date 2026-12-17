using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

// Internal renderer, intentionally not registered with a hosted worker or HTTP
// endpoint. The supplied access adapter must re-establish the real user's
// authorized execution context; this class does not impersonate an identity.
public sealed class IndependentExportStreamingRenderer(IndependentReportSpoolCapture capture,
    IndependentStreamingCsvArchive csv,IndependentStreamingExcel excel,IndependentStreamingPdf pdf,
    IndependentReportFontPdfService fonts,IIndependentExportAccess access,IConfiguration configuration)
    :IIndependentExportRenderer
{
    public async Task<Stream> Render(IndependentExportJobRequest request,CancellationToken ct=default)
    {
        bool? expectedVisualFlag=null;
        var initialVisualFlag=configuration.GetValue<bool>("Report:EnableIndependentVisualLayout");
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if(!configuration.GetValue<bool>("ReportExport:Jobs:Renderer:Enabled")||
                (expectedVisualFlag!=null&&expectedVisualFlag!=configuration.GetValue<bool>("Report:EnableIndependentVisualLayout")))
                throw IndependentExportRowSpoolStorage.Denied();
        }
        Check();
        if(request==null||request.Format is not ("csv" or "xlsx" or "pdf"))
            throw IndependentExportRowSpoolStorage.Denied();
        await access.RequireCurrent(request,IndependentExportAccessOperation.Execute,ct);
        Check();
        BoundedRenderFile? output=null;
        try
        {
            await using(var snapshot=await capture.CapturePinned(request,ct))
            {
                if(request.Format=="pdf"&&snapshot.Report.Layout?.VisualLayout!=null)expectedVisualFlag=initialVisualFlag;
                Check();
                output=BoundedRenderFile.Create(configuration,Check);
                switch(request.Format)
                {
                    case "csv":await csv.Render(snapshot,output,ct);break;
                    case "xlsx":await excel.Render(snapshot,output,ct);break;
                    case "pdf":await pdf.Render(snapshot,output,fonts.RenderAsync,ct);break;
                    default:throw IndependentExportRowSpoolStorage.Denied();
                }
            }
            Check();
            await access.RequireCurrent(request,IndependentExportAccessOperation.Execute,ct);
            Check();
            await output!.Seal(ct);
            Check();
            var result=output;
            output=null;
            return result;
        }
        finally
        {
            if(output!=null)await output.DisposeAsync();
        }
    }

    // One exclusive DeleteOnClose file. Every write and length change is
    // budgeted, even when ZIP metadata is backpatched. After sealing, expose
    // only a readable/seekable stream to the worker. No public path.
    internal sealed class BoundedRenderFile:Stream
    {
        private readonly FileStream file;
        private readonly long max;
        private readonly Action check;
        private bool sealedFile;
        private BoundedRenderFile(FileStream file,long max,Action check)
        {this.file=file;this.max=max;this.check=check;}

        public static BoundedRenderFile Create(IConfiguration configuration,Action check)
        {
            check();
            var root=configuration["ReportExport:Jobs:Renderer:Root"];
            var max=configuration.GetValue("ReportExport:Jobs:Renderer:MaxOutputBytes",2_000_000_000L);
            var artifactMax=configuration.GetValue("ReportExport:Jobs:Storage:MaxArtifactBytes",2_000_000_000L);
            if(string.IsNullOrWhiteSpace(root)||!Path.IsPathFullyQualified(root)||
                max<1||max>1_000_000_000_000L||artifactMax<1||artifactMax>1_000_000_000_000L)
                throw IndependentExportRowSpoolStorage.Denied();
            root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if(root==Path.GetPathRoot(root))throw IndependentExportRowSpoolStorage.Denied();
            for(DirectoryInfo? part=new(root);part!=null;part=part.Parent)
            {
                var a=File.GetAttributes(part.FullName);
                if((a&FileAttributes.Directory)==0||(a&FileAttributes.ReparsePoint)!=0)
                    throw IndependentExportRowSpoolStorage.Denied();
            }
            var path=Path.Combine(root,".render-"+Guid.NewGuid().ToString("N"));
            var file=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,
                65536,FileOptions.Asynchronous|FileOptions.DeleteOnClose);
            return new(file,Math.Min(max,artifactMax),check);
        }
        private void Writable(long count)
        {
            check();
            if(sealedFile||count<0||file.Position>max||count>max-file.Position)
                throw IndependentExportRowSpoolStorage.Denied();
        }
        public async Task Seal(CancellationToken ct)
        {
            Writable(0);ct.ThrowIfCancellationRequested();
            if(file.Length<1||file.Length>max)throw IndependentExportRowSpoolStorage.Denied();
            await file.FlushAsync(ct);
            ct.ThrowIfCancellationRequested();check();
            file.Position=0;sealedFile=true;
        }
        public override bool CanRead=>file.CanRead;
        public override bool CanSeek=>file.CanSeek;
        public override bool CanWrite=>!sealedFile&&file.CanWrite;
        public override long Length=>file.Length;
        public override long Position
        {
            get=>file.Position;
            set
            {
                if(value<0||value>max)throw IndependentExportRowSpoolStorage.Denied();
                file.Position=value;
            }
        }
        public override long Seek(long offset,SeekOrigin origin)
        {
            var next=origin switch
            {
                SeekOrigin.Begin=>offset,
                SeekOrigin.Current=>checked(file.Position+offset),
                SeekOrigin.End=>checked(file.Length+offset),
                _=>throw new ArgumentOutOfRangeException(nameof(origin))
            };
            Position=next;return next;
        }
        public override void SetLength(long value)
        {
            Writable(0);
            if(value<0||value>max)throw IndependentExportRowSpoolStorage.Denied();
            file.SetLength(value);
        }
        public override void Flush(){if(!sealedFile)check();file.Flush();}
        public override Task FlushAsync(CancellationToken ct){if(!sealedFile)check();return file.FlushAsync(ct);}
        public override int Read(byte[] buffer,int offset,int count)=>file.Read(buffer,offset,count);
        public override int Read(Span<byte> buffer)=>file.Read(buffer);
        public override Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken ct)
            =>file.ReadAsync(buffer,offset,count,ct);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
            =>file.ReadAsync(buffer,ct);
        public override void Write(byte[] buffer,int offset,int count)
        {Writable(count);file.Write(buffer,offset,count);}
        public override void Write(ReadOnlySpan<byte> buffer)
        {Writable(buffer.Length);file.Write(buffer);}
        public override Task WriteAsync(byte[] buffer,int offset,int count,CancellationToken ct)
        {ct.ThrowIfCancellationRequested();Writable(count);return file.WriteAsync(buffer,offset,count,ct);}
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken ct=default)
        {ct.ThrowIfCancellationRequested();Writable(buffer.Length);return file.WriteAsync(buffer,ct);}
        public override void WriteByte(byte value){Writable(1);file.WriteByte(value);}
        protected override void Dispose(bool disposing){if(disposing)file.Dispose();base.Dispose(disposing);}
        public override async ValueTask DisposeAsync()
        {await file.DisposeAsync();GC.SuppressFinalize(this);}
    }
}
