using System.Data;
using System.Data.Common;
using System.Globalization;
using Application.Common.Exceptions;
using Dapper;

namespace Application.Core.Report_core.Queries;

// Only public output IDs are accepted; actual SQL aliases and types are resolved
// from the freshly compiled authorized report, including joins, filters and formulas.
public sealed record LegacyPivotMeasure(Guid MeasureGuid,string Label,string Operation,Guid? ValueOutputGuid=null);
public sealed record LegacyPivotRequest(IReadOnlyList<Guid> RowOutputGuids,IReadOnlyList<Guid> ColumnOutputGuids,
    IReadOnlyList<LegacyPivotMeasure> Measures,bool RowSubtotals=false,bool ColumnSubtotals=false);

public sealed record LegacyPivotUpdate(bool Remove,LegacyPivotRequest? Definition=null,IReadOnlyList<RuntimeValue>? Filters=null);

public static class LegacyReportPivot
{
    private static ServiceExeption Denied()=>new("ساخت جدول متقاطع گزارش امکان‌پذیر نیست؛ ستون‌ها، نوع مقادیر و حجم داده را بررسی کنید.");
    public static IReadOnlyList<TableConfig> SelectColumns(IReadOnlyList<TableConfig> columns,LegacyPivotRequest request)
    {
        if(request==null||request.RowOutputGuids==null||request.ColumnOutputGuids==null||request.Measures==null||
            request.RowOutputGuids.Count is <1 or >ReportAdvancedPivotContract.MaxDimensions||
            request.ColumnOutputGuids.Count is <1 or >ReportAdvancedPivotContract.MaxDimensions||
            request.Measures.Count is <1 or >ReportAdvancedPivotContract.MaxMeasures)throw Denied();
        var axes=request.RowOutputGuids.Concat(request.ColumnOutputGuids).ToArray();
        if(axes.Any(id=>id==Guid.Empty)||axes.Distinct().Count()!=axes.Length)throw Denied();

        TableConfig Column(Guid id)
        {
            var matches=columns.Where(c=>c.OutputGuid==id).ToArray();
            if(id==Guid.Empty||matches.Length!=1)throw Denied();
            return matches[0];
        }
        var result=axes.Select(Column).ToList();
        var ids=new HashSet<Guid>();
        foreach(var measure in request.Measures)
        {
            if(measure==null||measure.MeasureGuid==Guid.Empty||!ids.Add(measure.MeasureGuid)||
                string.IsNullOrWhiteSpace(measure.Label)||measure.Label.Length>256||measure.Label.Any(char.IsControl)||
                measure.Operation is not ("countRows" or "count" or "sum" or "avg" or "min" or "max"))throw Denied();
            if(measure.Operation=="countRows")
            {
                if(measure.ValueOutputGuid.HasValue)throw Denied();
                continue;
            }
            if(!measure.ValueOutputGuid.HasValue)throw Denied();
            var value=Column(measure.ValueOutputGuid.Value);
            if(measure.Operation!="count"&&!value.IsNumeric)throw Denied();
            if(!result.Any(c=>c.OutputGuid==value.OutputGuid))result.Add(value);
        }
        if(result.Select(c=>c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=result.Count)throw Denied();
        return result.AsReadOnly();
    }

    // A stale or inaccessible saved definition never prevents normal report execution.
    public static LegacyPivotRequest? Visible(IReadOnlyList<TableConfig> columns,LegacyPivotRequest? saved)
    {
        if(saved==null)return null;
        try{_=SelectColumns(columns,saved);return saved;}
        catch(ServiceExeption){return null;}
    }
    public static string BuildSql(string compiledSql,IReadOnlyList<TableConfig> columns)
    {
        if(columns.Count==0||string.IsNullOrWhiteSpace(compiledSql))throw Denied();
        return "SELECT "+string.Join(",",columns.Select(c=>"[pivot_rows]."+SqlSourceMetadata.Quote(c.Name)))+
            " FROM ("+compiledSql.Trim().TrimEnd(';')+") AS [pivot_rows]";
    }

    public static async Task<ReportAdvancedPivotResult> Read(Guid reportId,ReportGetQueryDTO compiled,LegacyPivotRequest request,
        IReadOnlyList<DapperParam> parameters,IDbConnection connection,CancellationToken ct)
    {
        var selected=SelectColumns(compiled.Columns,request);
        var values=new DynamicParameters();
        foreach(var p in parameters)values.Add(p.Name.TrimStart('@'),p.Value);
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        var token=budget.Token;
        try
        {
            using var reader=await connection.ExecuteReaderAsync(new CommandDefinition(BuildSql(compiled.Query,selected),
                values,commandTimeout:25,cancellationToken:token));
            if(reader.FieldCount!=selected.Count)throw Denied();
            var metadata=reader.GetSchemaTable();
            if(metadata==null||metadata.Rows.Count!=selected.Count)throw Denied();
            var schema=new IndependentDatasetSchema(reportId,selected.Select((c,i)=>Describe(reader,metadata.Rows[i],c,i+1)).ToArray());
            TableLayoutField Field(Guid id)=>TableLayoutField.From(schema.Columns[selected.ToList().FindIndex(c=>c.OutputGuid==id)]);
            var definition=new ReportAdvancedPivotDefinition(2,reportId,request.RowOutputGuids.Select(Field).ToArray(),
                request.ColumnOutputGuids.Select(Field).ToArray(),request.Measures.Select(m=>new ReportPivotMeasure(
                    m.MeasureGuid,m.Label,m.Operation,m.ValueOutputGuid.HasValue?Field(m.ValueOutputGuid.Value):null)).ToArray())
                    {RowSubtotals=request.RowSubtotals,ColumnSubtotals=request.ColumnSubtotals};
            _=ReportAdvancedPivotContract.Freeze(schema,definition);
            // Stream every authorized row through the existing exact aggregate
            // engine. No TOP limit, no retained list of source rows and no
            // partial result when the query is cancelled or exceeds matrix limits.
            async Task<long> ReadRows(Func<IReadOnlyList<string?>,CancellationToken,ValueTask> sink,CancellationToken readToken)
            {
                long delivered=0;
                while(reader is DbDataReader asyncReader?await asyncReader.ReadAsync(readToken):reader.Read())
                {
                    readToken.ThrowIfCancellationRequested();
                    var row=new string?[selected.Count];
                    for(var i=0;i<row.Length;i++)
                    {
                        if(reader.IsDBNull(i))continue;
                        var cell=Cell(reader.GetValue(i));
                        if(cell.Length>32767)throw Denied();
                        row[i]=cell;
                    }
                    await sink(row,readToken);delivered++;
                }
                if(reader is DbDataReader asyncResult?await asyncResult.NextResultAsync(readToken):reader.NextResult())throw Denied();
                return delivered;
            }
            return await ReportAdvancedPivotContract.EvaluateLegacyStreaming(schema,definition,ReadRows,token);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new ServiceExeption("زمان محاسبه جدول متقاطع بیش از حد مجاز بود؛ فیلتر گزارش را محدود کنید.");}
        catch(OverflowException){throw Denied();}
        catch(DbException){throw Denied();}
    }

    private static CustomQueryVerifiedColumn Describe(IDataReader reader,DataRow metadata,TableConfig column,int ordinal)
    {
        var name=reader.GetDataTypeName(ordinal-1).ToLowerInvariant();
        byte Number(string key,byte fallback=0)=>metadata.Table.Columns.Contains(key)&&metadata[key]!=DBNull.Value
            ?Convert.ToByte(metadata[key],CultureInfo.InvariantCulture):fallback;
        // Exact-number aggregates use the existing bounded decimal/integer engine.
        // SQL aggregates often widen precision to 38. Bound the exact-value
        // contract to 28 digits; Evaluate rejects each out-of-range value,
        // never rounds it. MONEY is represented as exact decimal.
        var (type,precision,scale)=name switch
        {
            "tinyint"=>(48,(byte)3,(byte)0),"smallint"=>(52,(byte)5,(byte)0),"int"=>(56,(byte)10,(byte)0),
            "bigint"=>(127,(byte)19,(byte)0),
            "decimal" or "numeric"=>(106,(byte)Math.Min(28,(int)Number("NumericPrecision")),Number("NumericScale")),
            "money"=>(106,(byte)19,(byte)4),"smallmoney"=>(106,(byte)10,(byte)4),
            "real" or "float"=>(62,(byte)0,(byte)0),
            "nvarchar" or "nchar" or "varchar" or "char" or "text" or "ntext"=>(231,(byte)0,(byte)0),
            "date" or "datetime" or "datetime2" or "datetimeoffset" or "smalldatetime" or "time"=>(42,(byte)0,(byte)0),
            "uniqueidentifier"=>(36,(byte)0,(byte)0),"bit"=>(104,(byte)0,(byte)0),
            _=>throw Denied()
        };
        return new(ordinal,SemanticLabels.Title(column.PersianName,column.Name,"ستون "+ordinal),type,name,0,precision,scale,true);
    }

    private static string Cell(object value)=>value switch
    {
        string s=>s,Guid g=>g.ToString("D"),bool b=>b?"true":"false",
        DateTime date=>date.ToString("O",CultureInfo.InvariantCulture),
        DateTimeOffset date=>date.ToString("O",CultureInfo.InvariantCulture),
        TimeSpan time=>time.ToString("c",CultureInfo.InvariantCulture),
        byte or short or int or long or decimal or float or double=>((IFormattable)value).ToString(null,CultureInfo.InvariantCulture),
        _=>throw Denied()
    };
}
