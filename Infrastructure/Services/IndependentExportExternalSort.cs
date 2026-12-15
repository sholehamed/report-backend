using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

// Internal sort of a stable private spool by exact ordinal string keys.
// At most one bounded in-memory run and two merge cursors are active.
// Binary carry merging bounds the live run handles logarithmically.
public sealed class IndependentExportExternalSort(IndependentExportRowSpoolStorage storage,IConfiguration configuration)
{
    public async Task<IndependentExportRowSpool> Sort(IndependentExportRowSpool source,
        IReadOnlyList<int> keyOrdinals,CancellationToken ct=default)
    {
        void RequireEnabled()
        {
            if(!configuration.GetValue<bool>("ReportExport:Jobs:Spool:Sort:Enabled"))
                throw IndependentExportRowSpoolStorage.Denied();
        }
        RequireEnabled();ct.ThrowIfCancellationRequested();
        var maxRows=configuration.GetValue("ReportExport:Jobs:Spool:Sort:MaxRunRows",4096);
        var maxMemory=configuration.GetValue("ReportExport:Jobs:Spool:Sort:MaxRunMemoryBytes",16_777_216L);
        var maxDisk=configuration.GetValue("ReportExport:Jobs:Spool:Sort:MaxWorkingBytes",4_000_000_000L);
        if(source==null||keyOrdinals==null||keyOrdinals.Count is <1 or >4||
            maxRows is <1 or >32768||maxMemory is <4194304 or >134217728||
            maxDisk is <1 or >1_000_000_000_000L)throw IndependentExportRowSpoolStorage.Denied();
        var keys=keyOrdinals.ToArray();
        if(keys.Distinct().Count()!=keys.Length||keys.Any(k=>k<0||k>=source.Columns))
            throw IndependentExportRowSpoolStorage.Denied();
        int Compare(IReadOnlyList<string?> a,IReadOnlyList<string?> b)
        {
            foreach(var k in keys)
            {
                var cmp=StringComparer.Ordinal.Compare(a[k],b[k]);
                if(cmp!=0)return cmp;
            }
            return 0;
        }

        // Charge retained references, array/string overhead and UTF-16 payload.
        // This is a conservative run-payload budget, not an OS RSS guarantee.
        static long Charge(IReadOnlyList<string?> row)
            =>128L+row.Count*48L+row.Sum(s=>s==null?0L:2L*s.Length);

        var levels=new IndependentExportRowSpool?[64];
        var owned=new HashSet<IndependentExportRowSpool>();
        var pending=new List<IReadOnlyList<string?>>();
        long pendingBytes=0,liveBytes=0,read=0;

        async Task<IndependentExportRowSpool> Write(
            Func<Func<IReadOnlyList<string?>,CancellationToken,ValueTask>,CancellationToken,Task<long>> produce)
        {
            RequireEnabled();ct.ThrowIfCancellationRequested();
            var spool=await storage.CaptureWithin(source.Columns,produce,maxDisk-liveBytes,ct);
            owned.Add(spool);
            liveBytes=checked(liveBytes+spool.Bytes);
            return spool;
        }

        async Task Release(IndependentExportRowSpool run)
        {
            await run.DisposeAsync();
            owned.Remove(run);liveBytes-=run.Bytes;
        }

        async Task<IndependentExportRowSpool> Merge(IndependentExportRowSpool a,IndependentExportRowSpool b)
        {
            var merged=await Write(async(sink,token)=>{
                await using var left=a.ReadRows(token).GetAsyncEnumerator();
                await using var right=b.ReadRows(token).GetAsyncEnumerator();
                bool hasA=await left.MoveNextAsync(),hasB=await right.MoveNextAsync();
                long count=0;
                while(hasA||hasB)
                {
                    token.ThrowIfCancellationRequested();
                    if(hasA&&(!hasB||Compare(left.Current,right.Current)<=0))
                    {
                        await sink(left.Current,token);
                        hasA=await left.MoveNextAsync();
                    }
                    else
                    {
                        await sink(right.Current,token);
                        hasB=await right.MoveNextAsync();
                    }
                    count=checked(count+1);
                }
                if(count!=checked(a.Rows+b.Rows))throw IndependentExportRowSpoolStorage.Denied();
                return count;
            });
            if(merged.Rows!=checked(a.Rows+b.Rows)||merged.Bytes!=checked(a.Bytes+b.Bytes))
                throw IndependentExportRowSpoolStorage.Denied();
            await Release(a);await Release(b);
            return merged;
        }

        async Task Flush()
        {
            if(pending.Count==0)return;
            ct.ThrowIfCancellationRequested();
            // The input index provides a stable tie breaker within this run.
            var ordered=pending.Select((row,index)=>(row,index)).ToArray();
            Array.Sort(ordered,(a,b)=>{
                var cmp=Compare(a.row,b.row);
                return cmp!=0?cmp:a.index.CompareTo(b.index);
            });
            var run=await Write(async(sink,token)=>{
                foreach(var item in ordered)await sink(item.row,token);
                return ordered.LongLength;
            });
            pending.Clear();pendingBytes=0;
            for(var level=0;level<levels.Length;level++)
            {
                if(levels[level] is not { } older){levels[level]=run;return;}
                levels[level]=null;
                run=await Merge(older,run);
            }
            throw IndependentExportRowSpoolStorage.Denied();
        }

        try
        {
            var count=await source.Replay(async(row,token)=>{
                token.ThrowIfCancellationRequested();
                if(row.Count!=source.Columns||keys.Any(k=>row[k] is {Length:>256}))
                    throw IndependentExportRowSpoolStorage.Denied();
                var charge=Charge(row);
                if(charge>maxMemory)throw IndependentExportRowSpoolStorage.Denied();
                if(pending.Count>=maxRows||charge>maxMemory-pendingBytes)await Flush();
                pending.Add(row);pendingBytes+=charge;
                read=checked(read+1);
            },ct);
            if(count!=source.Rows||read!=source.Rows)throw IndependentExportRowSpoolStorage.Denied();
            await Flush();
            IndependentExportRowSpool? final=null;
            // Higher levels contain older runs; preserve original order on ties.
            for(var level=levels.Length-1;level>=0;level--)
                if(levels[level] is { } run)final=final==null?run:await Merge(final,run);
            final??=await Write((sink,token)=>Task.FromResult(0L));
            RequireEnabled();ct.ThrowIfCancellationRequested();
            if(final.Rows!=source.Rows||final.Bytes!=source.Bytes||owned.Count!=1)
                throw IndependentExportRowSpoolStorage.Denied();
            owned.Remove(final);
            return final;
        }
        finally
        {
            List<Exception>? errors=null;
            foreach(var run in owned)
            {
                try{await run.DisposeAsync();}
                catch(Exception ex){(errors??=new()).Add(ex);}
            }
            if(errors!=null)throw new AggregateException(errors);
        }
    }
}
