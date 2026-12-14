using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public sealed record TableGrouping(int ContractVersion,Guid GroupingGuid,IReadOnlyList<Guid> KeyColumnGuids);
public sealed record TableGroupSubtotal(IReadOnlyList<string?> Key,int RowCount,IReadOnlyList<TableFooterValue> Cells);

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
