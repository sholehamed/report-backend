using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using Application.Common.Exceptions;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

// A private, handle-owned, sequential spool. No public path, durable publication,
// or authorization decision. Use only a trusted producer that awaits every sink
// invocation and returns its successful, post-validation row count.
public sealed class IndependentExportRowSpoolStorage(IConfiguration configuration)
{
    internal static ServiceExeption Denied()=>new("فضای موقت خروجی گزارش معتبر نیست یا در دسترس نیست.");

    private (string Root,long MaxBytes) Policy()
    {
        if(!configuration.GetValue<bool>("ReportExport:Jobs:Spool:Enabled"))throw Denied();
        var configured=configuration["ReportExport:Jobs:Spool:Root"];
        var max=configuration.GetValue("ReportExport:Jobs:Spool:MaxDatasetBytes",2_000_000_000L);
        if(string.IsNullOrWhiteSpace(configured)||!Path.IsPathFullyQualified(configured)||
            max<1||max>1_000_000_000_000L)throw Denied();
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured));
        if(root==Path.GetPathRoot(root))throw Denied();
        // Pre-provision a dedicated private, quota-managed directory outside web roots.
        for(DirectoryInfo? part=new(root);part!=null;part=part.Parent)
        {
            var attributes=File.GetAttributes(part.FullName);
            if((attributes&FileAttributes.Directory)==0||(attributes&FileAttributes.ReparsePoint)!=0)throw Denied();
        }
        return(root,max);
    }

    public Task<IndependentExportRowSpool> Capture(int columns,
        Func<Func<IReadOnlyList<string?>,CancellationToken,ValueTask>,CancellationToken,Task<long>> produce,
        CancellationToken ct=default)
        =>CaptureWithin(columns,produce,long.MaxValue,ct);

    // Per-report remaining bytes are enforced before every write, not after
    // capturing an oversized dataset. A zero remaining budget permits empty data.
    internal async Task<IndependentExportRowSpool> CaptureWithin(int columns,
        Func<Func<IReadOnlyList<string?>,CancellationToken,ValueTask>,CancellationToken,Task<long>> produce,
        long remainingBytes,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(columns is <1 or >64||produce==null||remainingBytes<0)throw Denied();
        var policy=Policy();
        var maxBytes=Math.Min(policy.MaxBytes,remainingBytes);
        var path=Path.Combine(policy.Root,".rows-"+Guid.NewGuid().ToString("N"));
        // Exclusive handle for both writing and replay; no filename is returned.
        // DeleteOnClose handles normal disposal; crash cleanup is an operator concern.
        var file=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,
            FileOptions.Asynchronous|FileOptions.DeleteOnClose|FileOptions.SequentialScan);
        try
        {
            var buffer=new byte[columns*(4+IndependentExportRowSpool.MaxCellBytes)];
            long rows=0,bytes=0;
            int writing=0;
            bool closed=false;
            int failed=0;
            async ValueTask Append(IReadOnlyList<string?> row,CancellationToken token)
            {
                if(Interlocked.CompareExchange(ref writing,1,0)!=0)
                {Interlocked.Exchange(ref failed,1);throw Denied();}
                try
                {
                    if(closed||Volatile.Read(ref failed)!=0||row==null||row.Count!=columns)throw Denied();
                    ct.ThrowIfCancellationRequested();token.ThrowIfCancellationRequested();
                    int offset=0;
                    for(var i=0;i<columns;i++)
                    {
                        var value=row[i];
                        if(value!=null&&value.Length>8000)throw Denied();
                        var length=value==null?-1:IndependentExportRowSpool.Utf8.GetByteCount(value);
                        if(length>IndependentExportRowSpool.MaxCellBytes)throw Denied();
                        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offset,4),length);
                        offset+=4;
                        if(length>0)
                        {
                            offset+=IndependentExportRowSpool.Utf8.GetBytes(value!.AsSpan(),buffer.AsSpan(offset,length));
                        }
                    }
                    if(offset>maxBytes-bytes)throw Denied();
                    if(token==ct||!ct.CanBeCanceled||!token.CanBeCanceled)
                        await file.WriteAsync(buffer.AsMemory(0,offset),token.CanBeCanceled?token:ct);
                    else
                    {
                        using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct,token);
                        await file.WriteAsync(buffer.AsMemory(0,offset),linked.Token);
                    }
                    bytes+=offset;rows=checked(rows+1);
                }
                catch{Interlocked.Exchange(ref failed,1);throw;}
                finally{Volatile.Write(ref writing,0);}
            }

            var reported=await produce(Append,ct);
            closed=true;
            ct.ThrowIfCancellationRequested();
            if(Volatile.Read(ref failed)!=0||Volatile.Read(ref writing)!=0||reported!=rows||
                !configuration.GetValue<bool>("ReportExport:Jobs:Spool:Enabled"))throw Denied();
            await file.FlushAsync(ct);
            if(file.Length!=bytes)throw Denied();
            file.Position=0;
            return new IndependentExportRowSpool(file,columns,rows,bytes);
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
    }
}

// Read-only logical handle, sequential replay with awaited backpressure.
// Only one Replay or Dispose operation at a time; no external access to the file.
public sealed class IndependentExportRowSpool:IAsyncDisposable
{
    internal const int MaxCellBytes=24_000;
    internal static readonly UTF8Encoding Utf8=new(false,true);
    private readonly FileStream file;
    private int busy,disposed;
    public int Columns {get;}
    public long Rows {get;}
    public long Bytes {get;}

    internal IndependentExportRowSpool(FileStream file,int columns,long rows,long bytes)
    {
        this.file=file;Columns=columns;Rows=rows;Bytes=bytes;
    }

    public async Task<long> Replay(Func<IReadOnlyList<string?>,CancellationToken,ValueTask> sink,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(sink==null)throw IndependentExportRowSpoolStorage.Denied();
        long count=0;
        await foreach(var row in ReadRows(ct))
        {
            await sink(row,ct);
            count=checked(count+1);
        }
        ct.ThrowIfCancellationRequested();
        return count;
    }

    // Exclusive sequential cursor for private run merging. Full enumeration
    // verifies row count and EOF; early disposal only releases the busy guard.
    internal async IAsyncEnumerable<IReadOnlyList<string?>> ReadRows([EnumeratorCancellation] CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(Interlocked.CompareExchange(ref busy,1,0)!=0)throw IndependentExportRowSpoolStorage.Denied();
        try
        {
            if(Volatile.Read(ref disposed)!=0)throw new ObjectDisposedException(nameof(IndependentExportRowSpool));
            if(file.Length!=Bytes)throw IndependentExportRowSpoolStorage.Denied();
            file.Position=0;
            var prefix=new byte[4];
            var cell=new byte[MaxCellBytes];
            long count=0;
            while(count<Rows)
            {
                ct.ThrowIfCancellationRequested();
                var row=new string?[Columns];
                for(var i=0;i<Columns;i++)
                {
                    await file.ReadExactlyAsync(prefix.AsMemory(),ct);
                    var length=BinaryPrimitives.ReadInt32LittleEndian(prefix);
                    if(length==-1)continue;
                    if(length<0||length>MaxCellBytes||length>Bytes-file.Position)throw IndependentExportRowSpoolStorage.Denied();
                    await file.ReadExactlyAsync(cell.AsMemory(0,length),ct);
                    row[i]=Utf8.GetString(cell,0,length);
                    if(row[i]!.Length>8000)throw IndependentExportRowSpoolStorage.Denied();
                }
                yield return Array.AsReadOnly(row);
                count++;
            }
            if(file.Position!=Bytes||file.Length!=Bytes)throw IndependentExportRowSpoolStorage.Denied();
            ct.ThrowIfCancellationRequested();
        }
        finally{Volatile.Write(ref busy,0);}
    }

    public async ValueTask DisposeAsync()
    {
        if(Interlocked.CompareExchange(ref busy,1,0)!=0)throw IndependentExportRowSpoolStorage.Denied();
        try
        {
            if(Interlocked.Exchange(ref disposed,1)==0)await file.DisposeAsync();
        }
        finally{Volatile.Write(ref busy,0);}
    }
}
