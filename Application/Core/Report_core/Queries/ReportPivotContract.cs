using System.Globalization;
using Application.Common.Exceptions;
using static Application.Core.Report_core.Queries.ReportTableFooterContract;

namespace Application.Core.Report_core.Queries;

public sealed record ReportPivotDefinition(int ContractVersion,Guid DatasetGuid,TableLayoutField Row,
    TableLayoutField Column,string Operation,TableLayoutField? Value=null);
public sealed record ReportPivotRow(string? Category,IReadOnlyList<string?> Cells,string? Total);
public sealed record ReportPivotResult(Guid DatasetGuid,long SourceRows,IReadOnlyList<string?> Columns,
    IReadOnlyList<ReportPivotRow> Rows,IReadOnlyList<string?> ColumnTotals,string? GrandTotal);

public static class ReportPivotContract
{
    public const int MaxRowCategories=256;
    public const int MaxColumnCategories=64;
    private static ServiceExeption Denied()=>new("ساختار یا حجم جدول متقاطع گزارش معتبر نیست.");
    public static ReportPivotDefinition Freeze(IndependentDatasetSchema schema,ReportPivotDefinition definition)
    {
        if(schema==null||definition==null||definition.ContractVersion!=1||definition.DatasetGuid==Guid.Empty||
            schema.DatasetGuid!=definition.DatasetGuid||schema.Columns==null||
            schema.Columns.Count is <1 or >ReportTableLayoutContract.MaxColumns)throw Denied();
        for(var i=0;i<schema.Columns.Count;i++)
            if(schema.Columns[i]==null||schema.Columns[i].Ordinal!=i+1)throw Denied();
        void Field(TableLayoutField? field)
        {
            if(field==null||field.Ordinal<1||field.Ordinal>schema.Columns.Count||
                field!=TableLayoutField.From(schema.Columns[field.Ordinal-1]))throw Denied();
        }
        Field(definition.Row);Field(definition.Column);
        if(definition.Row.Ordinal==definition.Column.Ordinal||
            definition.Operation is not ("countRows" or "count" or "sum" or "avg" or "min" or "max"))throw Denied();
        if(definition.Operation=="countRows")
        {
            if(definition.Value!=null)throw Denied();
        }
        else
        {
            Field(definition.Value);
            if(definition.Operation!="count")_=NumericScale(definition.Value!);
        }
        return definition;
    }

    private readonly record struct Key(string? Text);
    internal sealed class Measure(ReportPivotDefinition definition)
    {
        private long count;
        private readonly NumericStats? numeric=definition.Operation is "countRows" or "count"?null:
            new NumericStats(NumericScale(definition.Value!));
        public void Add(IReadOnlyList<string?> row)
        {
            if(definition.Operation=="countRows"){count++;return;}
            var value=row[definition.Value!.Ordinal-1];
            if(value==null)return;
            if(numeric==null){count++;return;}
            numeric.Add(ParseUnits(value,definition.Value,numeric.Scale));
        }
        internal (System.Numerics.BigInteger Numerator,System.Numerics.BigInteger Denominator)? Exact()
        {
            if(numeric==null)return (count,1);
            if(numeric.Count==0)return null;
            var denominator=Pow10(numeric.Scale);
            return definition.Operation switch
            {
                "sum"=>(numeric.Sum,denominator),
                "min"=>(numeric.Min,denominator),
                "max"=>(numeric.Max,denominator),
                "avg"=>(numeric.Sum,denominator*numeric.Count),
                _=>throw Denied()
            };
        }
        public string? Result()
        {
            if(numeric==null)return count.ToString(CultureInfo.InvariantCulture);
            if(numeric.Count==0)return null;
            return definition.Operation switch
            {
                "sum"=>Format(numeric.Sum,numeric.Scale),
                "min"=>Format(numeric.Min,numeric.Scale),
                "max"=>Format(numeric.Max,numeric.Scale),
                "avg"=>Format(RoundRatio(numeric.Sum*Pow10(6),numeric.Count*Pow10(numeric.Scale)),6),
                _=>throw Denied()
            };
        }
    }

    // Only the authorized complete dataset reader may supply rows here.
    public static ReportPivotResult Evaluate(IndependentDatasetSchema schema,ReportPivotDefinition requested,
        IReadOnlyList<IReadOnlyList<string?>> rows,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var definition=Freeze(schema,requested);
        if(rows==null||rows.Count>MaxRows)throw Denied();
        var rowTotals=new Dictionary<Key,Measure>();
        var columnTotals=new Dictionary<Key,Measure>();
        var cells=new Dictionary<(Key Row,Key Column),Measure>();
        var grand=new Measure(definition);
        Measure Get<TKey>(Dictionary<TKey,Measure> map,TKey key,int limit) where TKey:notnull
        {
            if(map.TryGetValue(key,out var existing))return existing;
            if(map.Count>=limit)throw Denied();
            var value=new Measure(definition);map.Add(key,value);return value;
        }
        foreach(var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if(row==null||row.Count!=schema.Columns.Count)throw Denied();
            var r=new Key(row[definition.Row.Ordinal-1]);var c=new Key(row[definition.Column.Ordinal-1]);
            if(r.Text?.Length>256||c.Text?.Length>256)throw Denied();
            Get(rowTotals,r,MaxRowCategories).Add(row);
            Get(columnTotals,c,MaxColumnCategories).Add(row);
            Get(cells,(r,c),MaxRowCategories*MaxColumnCategories).Add(row);
            grand.Add(row);
        }
        var sortedColumns=columnTotals.Keys.OrderBy(k=>k.Text,StringComparer.Ordinal).ToArray();
        var sortedRows=rowTotals.Keys.OrderBy(k=>k.Text,StringComparer.Ordinal).ToArray();
        var empty=new Measure(definition).Result();
        var result=sortedRows.Select(r=>new ReportPivotRow(r.Text,
            Array.AsReadOnly(sortedColumns.Select(c=>cells.TryGetValue((r,c),out var m)?m.Result():empty).ToArray()),
            rowTotals[r].Result())).ToArray();
        ct.ThrowIfCancellationRequested();
        return new(definition.DatasetGuid,rows.Count,Array.AsReadOnly(sortedColumns.Select(c=>c.Text).ToArray()),
            Array.AsReadOnly(result),Array.AsReadOnly(sortedColumns.Select(c=>columnTotals[c].Result()).ToArray()),grand.Result());
    }
}
