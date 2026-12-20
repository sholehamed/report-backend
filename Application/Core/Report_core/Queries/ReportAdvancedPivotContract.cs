using System.Text.Json;
using System.Text.Json.Serialization;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public sealed record ReportPivotMeasure(Guid MeasureGuid,string Label,string Operation,TableLayoutField? Value=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] ReportPivotFormula? Formula=null);
public sealed record ReportAdvancedPivotDefinition(int ContractVersion,Guid DatasetGuid,
    IReadOnlyList<TableLayoutField> RowDimensions,IReadOnlyList<TableLayoutField> ColumnDimensions,
    IReadOnlyList<ReportPivotMeasure> Measures)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool RowSubtotals{get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool ColumnSubtotals{get;init;}
}
public sealed record ReportAdvancedPivotRow(IReadOnlyList<string?> Key,IReadOnlyList<IReadOnlyList<string?>> Cells,
    IReadOnlyList<string?> Totals);
public sealed record ReportAdvancedPivotResult(Guid DatasetGuid,long SourceRows,IReadOnlyList<ReportPivotMeasure> Measures,
    IReadOnlyList<IReadOnlyList<string?>> Columns,IReadOnlyList<ReportAdvancedPivotRow> Rows,
    IReadOnlyList<IReadOnlyList<string?>> ColumnTotals,IReadOnlyList<string?> GrandTotals);

public static class ReportAdvancedPivotContract
{
    public const int MaxDimensions=4;
    public const int MaxMeasures=8;
    public const int MaxValues=65_536;
    private static ServiceExeption Denied()=>new("ساختار یا حجم جدول متقاطع چندمحوره معتبر نیست.");

    public static ReportAdvancedPivotDefinition Freeze(IndependentDatasetSchema schema,ReportAdvancedPivotDefinition definition)
    {
        if(schema==null||definition==null||definition.ContractVersion!=2||definition.DatasetGuid==Guid.Empty||
            schema.DatasetGuid!=definition.DatasetGuid||definition.RowDimensions==null||
            definition.ColumnDimensions==null||definition.Measures==null||
            definition.RowDimensions.Count is <1 or >MaxDimensions||
            definition.ColumnDimensions.Count is <1 or >MaxDimensions||
            definition.Measures.Count is <1 or >MaxMeasures)throw Denied();
        var rows=definition.RowDimensions.ToArray();var columns=definition.ColumnDimensions.ToArray();
        var measures=definition.Measures.ToArray();
        var ordinals=new HashSet<int>();
        foreach(var field in rows.Concat(columns))
        {
            if(field==null||!ordinals.Add(field.Ordinal))throw Denied();
            // The V1 validator checks the complete schema and exact field shape.
            _=ReportPivotContract.Freeze(schema,new(1,definition.DatasetGuid,
                field,rows.Contains(field)?columns[0]:rows[0],"countRows"));
        }
        var ids=new HashSet<Guid>();
        for(var i=0;i<measures.Length;i++)
        {
            var measure=measures[i];
            if(measure==null||measure.MeasureGuid==Guid.Empty||!ids.Add(measure.MeasureGuid)||
                string.IsNullOrWhiteSpace(measure.Label)||measure.Label.Length>256||
                measure.Label.Any(char.IsControl))throw Denied();
            if(measure.Operation=="formula")
            {
                if(measure.Value!=null||measure.Formula==null)throw Denied();
            }
            else
            {
                if(measure.Formula!=null)throw Denied();
                _=ReportPivotContract.Freeze(schema,new(1,definition.DatasetGuid,rows[0],columns[0],measure.Operation,measure.Value));
            }
            measures[i]=measure with{Label=measure.Label.Trim()};
        }
        var baseIds=measures.Where(m=>m.Operation!="formula").Select(m=>m.MeasureGuid).ToHashSet();
        for(var i=0;i<measures.Length;i++)
            if(measures[i].Operation=="formula")
                measures[i]=measures[i] with{Formula=ReportPivotFormulaContract.Freeze(measures[i].Formula,baseIds)};
        return definition with{RowDimensions=Array.AsReadOnly(rows),ColumnDimensions=Array.AsReadOnly(columns),
            Measures=Array.AsReadOnly(measures)};
    }

    private sealed class AxisEntry(string?[] key,ReportPivotContract.Measure?[] totals)
    {
        public string?[] Key{get;}=key;
        public ReportPivotContract.Measure?[] Totals{get;}=totals;
    }
    private sealed class TupleComparer:IComparer<string?[]>
    {
        public int Compare(string?[]? a,string?[]? b)
        {
            if(ReferenceEquals(a,b))return 0;
            if(a==null)return -1;
            if(b==null)return 1;
            for(var i=0;i<Math.Min(a.Length,b.Length);i++)
            {
                var cmp=StringComparer.Ordinal.Compare(a[i],b[i]);
                if(cmp!=0)return cmp;
            }
            // A proper prefix represents a subtotal and follows its descendants.
            return b.Length.CompareTo(a.Length);
        }
    }

    public static ReportAdvancedPivotResult Evaluate(IndependentDatasetSchema schema,ReportAdvancedPivotDefinition requested,
        IReadOnlyList<IReadOnlyList<string?>> rows,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(rows==null||rows.Count>ReportTableFooterContract.MaxRows)throw Denied();
        var (add,finish)=Prepare(schema,requested);
        foreach(var row in rows){ct.ThrowIfCancellationRequested();add(row);}
        return finish(rows.Count,ct);
    }

    // Same limits and exact measure arithmetic as the advanced preview, sourced
    // from a private spool rather than a second query or retained full rows.
    public static async Task<ReportAdvancedPivotResult> EvaluateStreaming(IndependentDatasetSchema schema,
        ReportAdvancedPivotDefinition requested,long rowCount,IndependentDatasetRead replay,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(rowCount<0||rowCount>ReportTableFooterContract.MaxRows||replay==null)throw Denied();
        var (add,finish)=Prepare(schema,requested);
        long seen=0;
        var delivered=await replay((row,token)=>{
            token.ThrowIfCancellationRequested();ct.ThrowIfCancellationRequested();
            if(seen>=rowCount)throw Denied();
            add(row);seen++;
            return ValueTask.CompletedTask;
        },ct);
        if(seen!=rowCount||delivered!=rowCount)throw Denied();
        return finish(seen,ct);
    }

    // Ordinary report preview consumes the authorized reader once. Unlike an
    // independent dataset, it does not need to spool or materialize all input
    // rows. Keep matrix cardinality, per-field validation and the execution
    // cancellation budget; only the int-sized preview DTO bounds the row count.
    internal static async Task<ReportAdvancedPivotResult> EvaluateLegacyStreaming(IndependentDatasetSchema schema,
        ReportAdvancedPivotDefinition requested,IndependentDatasetRead read,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(read==null)throw Denied();
        var (add,finish)=Prepare(schema,requested);
        long seen=0;
        var delivered=await read((row,token)=>{
            token.ThrowIfCancellationRequested();ct.ThrowIfCancellationRequested();
            if(seen>=int.MaxValue)throw new ServiceExeption("تعداد ردیف‌ها از ظرفیت نمایش گزارش بیشتر است.");
            add(row);seen++;
            return ValueTask.CompletedTask;
        },ct);
        if(delivered!=seen)throw Denied();
        ct.ThrowIfCancellationRequested();
        return finish(seen,ct);
    }

    private static (Action<IReadOnlyList<string?>> Add,Func<long,CancellationToken,ReportAdvancedPivotResult> Finish)
        Prepare(IndependentDatasetSchema schema,ReportAdvancedPivotDefinition requested)
    {
        var def=Freeze(schema,requested);
        var plans=def.Measures.Select(m=>m.Operation=="formula"?null:new ReportPivotDefinition(1,def.DatasetGuid,def.RowDimensions[0],
            def.ColumnDimensions[0],m.Operation,m.Value)).ToArray();
        var indices=def.Measures.Select((m,i)=>(m.MeasureGuid,Index:i)).ToDictionary(x=>x.MeasureGuid,x=>x.Index);
        ReportPivotContract.Measure?[] NewMeasures()=>plans.Select(p=>p==null?null:new ReportPivotContract.Measure(p)).ToArray();
        IReadOnlyList<string?> Finish(ReportPivotContract.Measure?[] list)
        {
            var values=new string?[plans.Length];
            for(var i=0;i<values.Length;i++)
            {
                var formula=def.Measures[i].Formula;
                values[i]=formula==null?list[i]!.Result():
                    ReportPivotFormulaContract.Evaluate(formula,id=>list[indices[id]]!.Exact());
            }
            return Array.AsReadOnly(values);
        }
        void Add(ReportPivotContract.Measure?[] list,IReadOnlyList<string?> row)
        {
            foreach(var m in list)m?.Add(row);
        }
        var rowKeys=new Dictionary<string,AxisEntry>(StringComparer.Ordinal);
        var colKeys=new Dictionary<string,AxisEntry>(StringComparer.Ordinal);
        var cells=new Dictionary<(string Row,string Column),ReportPivotContract.Measure?[]>();
        var grand=NewMeasures();
        var rowLeaves=new HashSet<string>(StringComparer.Ordinal);
        var colLeaves=new HashSet<string>(StringComparer.Ordinal);
        IReadOnlyList<string> GetKeys(Dictionary<string,AxisEntry> map,HashSet<string> leaves,
            IReadOnlyList<TableLayoutField> fields,IReadOnlyList<string?> row,int limit,bool subtotals)
        {
            var values=fields.Select(f=>row[f.Ordinal-1]).ToArray();
            if(values.Any(v=>v?.Length>256))throw Denied();
            // JSON array encoding is injective for well-formed Unicode strings.
            // Reject invalid surrogate sequences rather than collapsing distinct keys.
            foreach(var value in values)
                if(value!=null)
                    for(var i=0;i<value.Length;i++)
                        if(char.IsSurrogate(value[i]))
                        {
                            if(!char.IsHighSurrogate(value[i])||i+1>=value.Length||!char.IsLowSurrogate(value[i+1]))throw Denied();
                            i++;
                        }
            var leaf=JsonSerializer.Serialize(values);
            if(leaves.Add(leaf)&&leaves.Count>limit)throw Denied();
            var keys=new List<string>(fields.Count);
            for(var length=values.Length;length>=(subtotals?1:values.Length);length--)
            {
                var prefix=length==values.Length?values:values[..length];
                var key=length==values.Length?leaf:JsonSerializer.Serialize(prefix);
                if(!map.ContainsKey(key))map.Add(key,new(prefix,NewMeasures()));
                keys.Add(key);
            }
            return keys;
        }
        void AddRow(IReadOnlyList<string?> row)
        {
            if(row==null||row.Count!=schema.Columns.Count)throw Denied();
            var rowScopes=GetKeys(rowKeys,rowLeaves,def.RowDimensions,row,ReportPivotContract.MaxRowCategories,def.RowSubtotals);
            var columnScopes=GetKeys(colKeys,colLeaves,def.ColumnDimensions,row,ReportPivotContract.MaxColumnCategories,def.ColumnSubtotals);
            if((long)(rowKeys.Count+1)*(colKeys.Count+1)*plans.Length>MaxValues)throw Denied();
            foreach(var r in rowScopes)
            {
                Add(rowKeys[r].Totals,row);
                foreach(var c in columnScopes)
                {
                    if(!cells.TryGetValue((r,c),out var measures))cells.Add((r,c),measures=NewMeasures());
                    Add(measures,row);
                }
            }
            foreach(var c in columnScopes)Add(colKeys[c].Totals,row);
            Add(grand,row);
        }
        ReportAdvancedPivotResult Complete(long rowCount,CancellationToken ct)
        {
            var comparer=new TupleComparer();
            var orderedRows=rowKeys.OrderBy(p=>p.Value.Key,comparer).ToArray();
            var orderedColumns=colKeys.OrderBy(p=>p.Value.Key,comparer).ToArray();
            var empty=Finish(NewMeasures());
            var result=new List<ReportAdvancedPivotRow>(orderedRows.Length);
            foreach(var r in orderedRows)
            {
                ct.ThrowIfCancellationRequested();
                result.Add(new(Array.AsReadOnly(r.Value.Key),
                    Array.AsReadOnly(orderedColumns.Select(c=>cells.TryGetValue((r.Key,c.Key),out var m)?Finish(m):empty).ToArray()),
                    Finish(r.Value.Totals)));
            }
            ct.ThrowIfCancellationRequested();
            return new(def.DatasetGuid,rowCount,def.Measures,
                Array.AsReadOnly(orderedColumns.Select(c=>(IReadOnlyList<string?>)Array.AsReadOnly(c.Value.Key)).ToArray()),
                result.AsReadOnly(),Array.AsReadOnly(orderedColumns.Select(c=>Finish(c.Value.Totals)).ToArray()),Finish(grand));
        }
        return (AddRow,Complete);
    }
}
