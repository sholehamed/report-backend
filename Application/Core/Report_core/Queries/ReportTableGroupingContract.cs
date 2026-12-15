using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public sealed record TableGrouping(int ContractVersion,Guid GroupingGuid,IReadOnlyList<Guid> KeyColumnGuids);
public sealed record TableGroupSubtotal(IReadOnlyList<string?> Key,int RowCount,IReadOnlyList<TableFooterValue> Cells);
public sealed record TableStreamingGroupSubtotal(IReadOnlyList<string?> Key,long RowCount,IReadOnlyList<TableFooterValue> Cells);

public static class ReportTableGroupingContract
{
    public const int Version=1;
    public const int MaxKeys=4;
    public const int MaxGroups=256;
    public const int MaxCells=8192;
    private static ServiceExeption Denied()=>new("ساختار یا محدوده گروه‌بندی گزارش معتبر نیست.");

    public static TableGrouping Freeze(ReportTableLayout table,IndependentDatasetSchema schema,TableGrouping grouping)
    {
        var layout=ReportTableLayoutContract.Compile(table,schema).Layout;
        if(grouping==null||grouping.ContractVersion!=Version||grouping.GroupingGuid==Guid.Empty||
            grouping.KeyColumnGuids==null||grouping.KeyColumnGuids.Count is <1 or >MaxKeys)throw Denied();
        var ids=grouping.KeyColumnGuids.ToArray();
        if(ids.Distinct().Count()!=ids.Length)throw Denied();
        var ordinals=new HashSet<int>();
        foreach(var id in ids)
        {
            var col=layout.Columns.SingleOrDefault(c=>c.ColumnGuid==id)??throw Denied();
            if(!ordinals.Add(col.Field.Ordinal))throw Denied();
            var field=col.Field;
            // Grouping operates on exact invariant text returned by the restricted verifier.
            // No SQL collation, implicit conversion, floating point or expression evaluation.
            if(field.SqlType is not (36 or 40 or 42 or 48 or 52 or 56 or 58 or 61 or 106 or 108 or 127 or 167 or 175 or 231 or 239)||
                field.MaxLength<0||field.MaxLength>8000)throw Denied();
        }
        return grouping with{KeyColumnGuids=Array.AsReadOnly(ids)};
    }

    // Only the trusted complete-read orchestration may supply the dataset snapshot.
    // The template GroupGuid identifies the grouping definition, not arbitrary row membership.
    public static IReadOnlyList<TableGroupSubtotal> Evaluate(ReportTableLayout table,IndependentDatasetSchema schema,
        TableGrouping grouping,ReportTableFooter footer,TableFooterSnapshot snapshot,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var layout=ReportTableLayoutContract.Compile(table,schema).Layout;
        var frozen=Freeze(layout,schema,grouping);
        if(footer==null||footer.Scope!="group"||footer.GroupGuid!=frozen.GroupingGuid||
            snapshot==null||snapshot.DatasetGuid!=layout.DatasetGuid||snapshot.Scope!="dataset"||
            snapshot.GroupGuid.HasValue||!snapshot.Complete||snapshot.Rows==null||
            snapshot.Rows.Count>ReportTableFooterContract.MaxRows)throw Denied();

        var template=ReportTableFooterContract.Evaluate(layout,schema,footer,
            new TableFooterSnapshot(layout.DatasetGuid,"group",frozen.GroupingGuid,true,Array.Empty<IReadOnlyList<string?>>())).Footer;
        var cellCount=template.Rows.Sum(r=>r.Cells.Count);
        var ordinals=frozen.KeyColumnGuids.Select(id=>layout.Columns.Single(c=>c.ColumnGuid==id).Field.Ordinal-1).ToArray();
        var groups=new SortedDictionary<string?[],List<IReadOnlyList<string?>>>(KeyComparer.Instance);
        var rows=0;
        foreach(var row in snapshot.Rows)
        {
            ct.ThrowIfCancellationRequested();
            if(row==null||row.Count!=schema.Columns.Count||++rows>ReportTableFooterContract.MaxRows)throw Denied();
            var key=ordinals.Select(i=>row[i]).ToArray();
            if(key.Any(s=>s!=null&&s.Length>256))throw Denied();
            if(!groups.TryGetValue(key,out var members))
            {
                if(groups.Count>=MaxGroups||(groups.Count+1)*cellCount>MaxCells)throw Denied();
                groups.Add(key,members=new());
            }
            members.Add(row);
        }
        var result=new List<TableGroupSubtotal>(groups.Count);
        foreach(var (key,members) in groups)
        {
            ct.ThrowIfCancellationRequested();
            var groupId=Guid.NewGuid();
            var evaluated=ReportTableFooterContract.Evaluate(layout,schema,template with{GroupGuid=groupId},
                new TableFooterSnapshot(layout.DatasetGuid,"group",groupId,true,members));
            result.Add(new(Array.AsReadOnly(key),members.Count,evaluated.Cells));
        }
        ct.ThrowIfCancellationRequested();
        return result.AsReadOnly();
    }

    // Replay must be a stable, complete private dataset, not a fresh database
    // query per pass. The sink is provisional until the entire operation succeeds.
    // Keep only the smallest next batch of distinct keys and their accumulators.
    // Evicted keys are strictly above the eventual batch boundary and will be
    // recomputed from the same spool on a later pass.
    public static async Task<long> EvaluateStreaming(ReportTableLayout table,IndependentDatasetSchema schema,
        TableGrouping grouping,ReportTableFooter footer,long expectedRows,IndependentDatasetRead replay,
        Func<TableStreamingGroupSubtotal,CancellationToken,ValueTask> sink,int batchSize=MaxGroups,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(expectedRows<0||replay==null||sink==null||batchSize is <1 or >MaxGroups)throw Denied();
        var layout=ReportTableLayoutContract.Compile(table,schema).Layout;
        var frozen=Freeze(layout,schema,grouping);
        if(footer==null||footer.Scope!="group"||footer.GroupGuid!=frozen.GroupingGuid)throw Denied();
        var template=ReportTableFooterContract.Prepare(layout,schema,footer);
        var capacity=Math.Min(batchSize,MaxCells/template.CellCount);
        if(capacity<1)throw Denied();
        var ordinals=frozen.KeyColumnGuids.Select(id=>layout.Columns.Single(c=>c.ColumnGuid==id).Field.Ordinal-1).ToArray();
        string?[]? after=null;
        long emitted=0,covered=0;
        bool more;
        do
        {
            ct.ThrowIfCancellationRequested();
            var groups=new SortedList<string?[],ReportTableFooterContract.FooterAccumulator>(KeyComparer.Instance);
            more=false;
            long delivered=0;
            var count=await replay((row,token)=>{
                ct.ThrowIfCancellationRequested();token.ThrowIfCancellationRequested();
                if(row==null||row.Count!=schema.Columns.Count)throw Denied();
                delivered=checked(delivered+1);
                var key=ordinals.Select(i=>row[i]).ToArray();
                if(key.Any(s=>s!=null&&s.Length>256))throw Denied();
                if(after!=null&&KeyComparer.Instance.Compare(key,after)<=0)return ValueTask.CompletedTask;
                if(!groups.TryGetValue(key,out var accumulator))
                {
                    if(groups.Count==capacity)
                    {
                        more=true;
                        if(KeyComparer.Instance.Compare(key,groups.Keys[groups.Count-1])>0)return ValueTask.CompletedTask;
                        groups.RemoveAt(groups.Count-1);
                    }
                    accumulator=template.Empty();
                    groups.Add(key,accumulator);
                }
                accumulator.Add(row);
                return ValueTask.CompletedTask;
            },ct);
            ct.ThrowIfCancellationRequested();
            if(count!=expectedRows||delivered!=expectedRows||(more&&groups.Count==0))throw Denied();
            foreach(var (key,accumulator) in groups)
            {
                ct.ThrowIfCancellationRequested();
                covered=checked(covered+accumulator.RowCount);
                if(covered>expectedRows)throw Denied();
                var result=accumulator.Complete();
                await sink(new(Array.AsReadOnly(key),accumulator.RowCount,result.Cells),ct);
                emitted=checked(emitted+1);
                after=key;
            }
        }
        while(more);
        ct.ThrowIfCancellationRequested();
        if(covered!=expectedRows)throw Denied();
        return emitted;
    }

    // One-pass aggregation over a stable private row stream ordered by the
    // exact grouping keys. The entire result remains provisional until EOF.
    public static async Task<long> EvaluateSortedStreaming(ReportTableLayout table,IndependentDatasetSchema schema,
        TableGrouping grouping,ReportTableFooter footer,long expectedRows,IndependentDatasetRead replay,
        Func<TableStreamingGroupSubtotal,CancellationToken,ValueTask> sink,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(expectedRows<0||replay==null||sink==null)throw Denied();
        var layout=ReportTableLayoutContract.Compile(table,schema).Layout;
        var frozen=Freeze(layout,schema,grouping);
        if(footer==null||footer.Scope!="group"||footer.GroupGuid!=frozen.GroupingGuid)throw Denied();
        var template=ReportTableFooterContract.Prepare(layout,schema,footer);
        var ordinals=frozen.KeyColumnGuids.Select(id=>layout.Columns.Single(c=>c.ColumnGuid==id).Field.Ordinal-1).ToArray();
        string?[]? current=null;
        var accumulator=template.Empty();
        long delivered=0,covered=0,emitted=0;
        async ValueTask Emit(CancellationToken token)
        {
            if(current==null)return;
            ct.ThrowIfCancellationRequested();token.ThrowIfCancellationRequested();
            covered=checked(covered+accumulator.RowCount);
            if(covered>expectedRows)throw Denied();
            var result=accumulator.Complete();
            await sink(new(Array.AsReadOnly(current),accumulator.RowCount,result.Cells),token);
            emitted=checked(emitted+1);
        }
        var count=await replay(async(row,token)=>{
            ct.ThrowIfCancellationRequested();token.ThrowIfCancellationRequested();
            if(row==null||row.Count!=schema.Columns.Count||delivered>=expectedRows)throw Denied();
            delivered++;
            var key=ordinals.Select(i=>row[i]).ToArray();
            if(key.Any(s=>s!=null&&s.Length>256))throw Denied();
            if(current==null)current=key;
            else
            {
                var cmp=KeyComparer.Instance.Compare(current,key);
                if(cmp>0)throw Denied();
                if(cmp<0)
                {
                    await Emit(token);
                    current=key;
                    accumulator=template.Empty();
                }
            }
            accumulator.Add(row);
        },ct);
        ct.ThrowIfCancellationRequested();
        if(count!=expectedRows||delivered!=expectedRows)throw Denied();
        await Emit(ct);
        ct.ThrowIfCancellationRequested();
        if(covered!=expectedRows)throw Denied();
        return emitted;
    }

    private sealed class KeyComparer:IComparer<string?[]>
    {
        public static readonly KeyComparer Instance=new();
        public int Compare(string?[]? a,string?[]? b)
        {
            if(ReferenceEquals(a,b))return 0;
            if(a==null)return -1;
            if(b==null)return 1;
            for(var i=0;i<Math.Min(a.Length,b.Length);i++)
            {
                var compared=StringComparer.Ordinal.Compare(a[i],b[i]);
                if(compared!=0)return compared;
            }
            return a.Length.CompareTo(b.Length);
        }
    }
}
