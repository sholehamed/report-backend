using System.Globalization;
using System.Numerics;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public sealed record TableFooterCell(Guid CellGuid,Guid StartColumnGuid,int ColSpan,string Kind,
    string? Label=null,string? Operation=null,Guid? ValueColumnGuid=null,Guid? DenominatorColumnGuid=null);
public sealed record TableFooterRow(IReadOnlyList<TableFooterCell> Cells);
public sealed record ReportTableFooter(int ContractVersion,Guid TableGuid,Guid DatasetGuid,string Scope,Guid? GroupGuid,
    IReadOnlyList<TableFooterRow> Rows);

// Internal trusted snapshot only. The future execution layer must establish authorization,
// exact dataset identity, group membership and completeness; never accept this from a client.
public sealed record TableFooterSnapshot(Guid DatasetGuid,string Scope,Guid? GroupGuid,bool Complete,
    IReadOnlyList<IReadOnlyList<string?>> Rows);
public sealed record TableFooterValue(Guid CellGuid,int Row,int Column,int ColSpan,string Kind,string? Value);
public sealed record EvaluatedTableFooter(ReportTableFooter Footer,IReadOnlyList<TableFooterValue> Cells);

public static class ReportTableFooterContract
{
    public const int Version=1;
    public const int MaxFooterRows=8;
    public const int MaxRows=10_000;
    public const int MaxVisibleRows=100;
    private static readonly CultureInfo Invariant=CultureInfo.InvariantCulture;
    private static ServiceExeption Denied()=>new("ساختار یا محدوده محاسبات پابرگ گزارش معتبر نیست.");

    public static EvaluatedTableFooter Evaluate(ReportTableLayout layout,IndependentDatasetSchema schema,
        ReportTableFooter footer,TableFooterSnapshot snapshot)
    {
        var accumulator=Prepare(layout,schema,footer);
        if(snapshot==null||snapshot.DatasetGuid!=footer.DatasetGuid||snapshot.Scope!=footer.Scope||
            snapshot.GroupGuid!=footer.GroupGuid||(!snapshot.Complete&&footer.Scope!="visibleRows")||
            snapshot.Rows==null||snapshot.Rows.Count>(footer.Scope=="visibleRows"?MaxVisibleRows:MaxRows))throw Denied();
        foreach(var row in snapshot.Rows)accumulator.Add(row);
        return accumulator.Complete();
    }

    // Only a trusted, complete private row source may call this path. The
    // producer must await each callback and return its verified full count.
    // Group membership requires a separate grouping orchestrator.
    public static async Task<EvaluatedTableFooter> EvaluateStreaming(ReportTableLayout layout,IndependentDatasetSchema schema,
        ReportTableFooter footer,IndependentDatasetRead read,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(read==null||footer==null||footer.Scope is not ("dataset" or "visibleRows"))throw Denied();
        var accumulator=Prepare(layout,schema,footer);
        long delivered=0;
        var count=await read((row,token)=>{
            ct.ThrowIfCancellationRequested();token.ThrowIfCancellationRequested();
            if(row==null||row.Count!=schema.Columns.Count)throw Denied();
            delivered=checked(delivered+1);
            // Preserve visibleRows semantics (first 100 rows), while still
            // completing and validating the private dataset replay.
            if(footer.Scope=="dataset"||delivered<=MaxVisibleRows)accumulator.Add(row);
            return ValueTask.CompletedTask;
        },ct);
        ct.ThrowIfCancellationRequested();
        if(count!=delivered)throw Denied();
        return accumulator.Complete();
    }

    internal static FooterAccumulator Prepare(ReportTableLayout layout,IndependentDatasetSchema schema,ReportTableFooter footer)
    {
        var table=ReportTableLayoutContract.Compile(layout,schema).Layout;
        if(footer==null||footer.ContractVersion!=Version||footer.TableGuid!=table.TableGuid||
            footer.DatasetGuid!=table.DatasetGuid||footer.Scope is not ("visibleRows" or "dataset" or "group")||
            (footer.Scope=="group"?(!footer.GroupGuid.HasValue||footer.GroupGuid==Guid.Empty):footer.GroupGuid.HasValue)||
            footer.Rows==null||footer.Rows.Count is <1 or >MaxFooterRows )throw Denied();

        var columns=table.Columns.ToDictionary(c=>c.ColumnGuid);
        var ids=new HashSet<Guid>();
        var frozenRows=new List<TableFooterRow>(footer.Rows.Count);
        for(var i=0;i<footer.Rows.Count;i++)
        {
            var row=footer.Rows[i];
            if(row==null||row.Cells==null||row.Cells.Count<1||row.Cells.Count>table.Columns.Count)throw Denied();
            var cells=new List<TableFooterCell>(row.Cells.Count);
            var position=0;
            foreach(var cell in row.Cells)
            {
                if(cell==null||cell.CellGuid==Guid.Empty||!ids.Add(cell.CellGuid)||position>=table.Columns.Count||
                    cell.StartColumnGuid!=table.Columns[position].ColumnGuid||cell.ColSpan<1||
                    cell.ColSpan>table.Columns.Count-position)throw Denied();
                position+=cell.ColSpan;
                if(cell.Kind=="label")
                {
                    if(string.IsNullOrWhiteSpace(cell.Label)||cell.Label.Any(char.IsControl)||
                        cell.Label.Trim().Length>256||cell.Operation!=null||cell.ValueColumnGuid.HasValue||
                        cell.DenominatorColumnGuid.HasValue)throw Denied();
                    cells.Add(cell with{Label=cell.Label.Trim()});
                }
                else if(cell.Kind=="blank")
                {
                    if(cell.Label!=null||cell.Operation!=null||cell.ValueColumnGuid.HasValue||cell.DenominatorColumnGuid.HasValue)throw Denied();
                    cells.Add(cell);
                }
                else if(cell.Kind=="aggregate")
                {
                    if(cell.Label!=null||cell.Operation is not ("countRows" or "count" or "sum" or "avg" or "min" or "max" or "percent"))throw Denied();
                    if(cell.Operation=="countRows")
                    {
                        if(cell.ValueColumnGuid.HasValue||cell.DenominatorColumnGuid.HasValue)throw Denied();
                    }
                    else
                    {
                        if(!cell.ValueColumnGuid.HasValue||!columns.TryGetValue(cell.ValueColumnGuid.Value,out var value))throw Denied();
                        if(cell.Operation!="count")_=NumericScale(value.Field);
                        if(cell.Operation=="percent")
                        {
                            if(!cell.DenominatorColumnGuid.HasValue||!columns.TryGetValue(cell.DenominatorColumnGuid.Value,out var denominator))throw Denied();
                            _=NumericScale(denominator.Field);
                        }
                        else if(cell.DenominatorColumnGuid.HasValue)throw Denied();
                    }
                    cells.Add(cell);
                }
                else throw Denied();
            }
            if(position!=table.Columns.Count)throw Denied();
            frozenRows.Add(new(cells.AsReadOnly()));
        }
        var frozen=footer with{Rows=frozenRows.AsReadOnly()};

        return new FooterAccumulator(schema.Columns.Count,table,frozen);
    }

    // One accumulator per logical scope. Memory depends on referenced columns,
    // not row population. The future group evaluator will reuse this contract.
    internal sealed class FooterAccumulator
    {
        private readonly int width;
        private readonly ReportTableLayout table;
        private readonly ReportTableFooter frozen;
        private readonly Dictionary<Guid,TableLayoutColumn> columns;
        private readonly Dictionary<int,TableLayoutField> numericFields;
        private readonly HashSet<int> countOrdinals;
        private readonly Dictionary<int,NumericStats> stats;
        private readonly Dictionary<int,long> counts;
        private long rowCount;
        public FooterAccumulator(int width,ReportTableLayout table,ReportTableFooter frozen)
        {
            this.width=width;this.table=table;this.frozen=frozen;
            columns=table.Columns.ToDictionary(c=>c.ColumnGuid);
            // Scan each referenced ordinal once, independent of how often it is used in the footer.
            var aggregateCells=frozen.Rows.SelectMany(row=>row.Cells).Where(c=>c.Kind=="aggregate").ToArray();
            numericFields=aggregateCells.Where(c=>c.Operation is not ("countRows" or "count"))
                .SelectMany(c=>c.DenominatorColumnGuid.HasValue?new[]{c.ValueColumnGuid!.Value,c.DenominatorColumnGuid.Value}:new[]{c.ValueColumnGuid!.Value})
                .Select(id=>columns[id].Field).Distinct().ToDictionary(f=>f.Ordinal);
            countOrdinals=aggregateCells.Where(c=>c.Operation=="count").Select(c=>columns[c.ValueColumnGuid!.Value].Field.Ordinal).ToHashSet();
            stats=numericFields.ToDictionary(pair=>pair.Key,pair=>new NumericStats(NumericScale(pair.Value)));
            counts=countOrdinals.ToDictionary(n=>n,_=>0L);
        }
        internal FooterAccumulator Empty()=>new(width,table,frozen);
        internal long RowCount=>rowCount;
        internal int CellCount=>frozen.Rows.Sum(r=>r.Cells.Count);

        public void Add(IReadOnlyList<string?> row)
        {
            if(row==null||row.Count!=width)throw Denied();
            rowCount=checked(rowCount+1);
            foreach(var n in countOrdinals)if(row[n-1]!=null)counts[n]=checked(counts[n]+1);
            foreach(var (ordinal,field) in numericFields)
                if(row[ordinal-1] is string value)stats[ordinal].Add(ParseUnits(value,field,stats[ordinal].Scale));
        }

        public EvaluatedTableFooter Complete()
        {
            string? Aggregate(TableFooterCell cell)
            {
                if(cell.Operation=="countRows")return rowCount.ToString(Invariant);
                var ordinal=columns[cell.ValueColumnGuid!.Value].Field.Ordinal;
                if(cell.Operation=="count")return counts[ordinal].ToString(Invariant);
                var a=stats[ordinal];
                if(a.Count==0)return null;
                return cell.Operation switch
                {
                    "sum"=>Format(a.Sum,a.Scale),
                    "min"=>Format(a.Min,a.Scale),
                    "max"=>Format(a.Max,a.Scale),
                    "avg"=>Format(RoundRatio(a.Sum*Pow10(6),a.Count*Pow10(a.Scale)),6),
                    "percent"=>Percent(a,stats[columns[cell.DenominatorColumnGuid!.Value].Field.Ordinal]),
                    _=>throw Denied()
                };
            }

            var values=new List<TableFooterValue>();
            for(var row=0;row<frozen.Rows.Count;row++)
            {
                var col=0;
                foreach(var cell in frozen.Rows[row].Cells)
                {
                    var value=cell.Kind=="aggregate"?Aggregate(cell):cell.Label;
                    values.Add(new(cell.CellGuid,row,col,cell.ColSpan,cell.Kind,value));
                    col+=cell.ColSpan;
                }
            }
            return new(frozen,values.AsReadOnly());
        }
    }

    internal static int NumericScale(TableLayoutField field)
        =>field.SqlType switch
        {
            48 or 52 or 56 or 127 when field.Scale==0=>0,
            106 or 108 when field.Precision is >=1 and <=28&&field.Scale<=8&&field.Scale<=field.Precision=>field.Scale,
            _=>throw Denied()
        };

    internal static BigInteger Pow10(int n)=>BigInteger.Pow(10,n);

    internal static BigInteger ParseUnits(string text,TableLayoutField field,int scale)
    {
        // Strict invariant decimal notation, no exponent/group separator, whitespace or precision loss.
        if(text.Length is <1 or >40)throw Denied();
        var negative=text[0]=='-';
        var unsigned=negative?text[1..]:text;
        var dot=unsigned.IndexOf('.');
        var whole=dot<0?unsigned:unsigned[..dot];
        var fraction=dot<0?"":unsigned[(dot+1)..];
        if(whole.Length==0||whole.Any(c=>c is <'0' or >'9')||
            (dot>=0&&(fraction.Length==0||fraction.Length>scale))||fraction.Any(c=>c is <'0' or >'9'))throw Denied();
        var units=BigInteger.Parse(whole+fraction.PadRight(scale,'0'),Invariant);
        if(negative)units=-units;
        var valid=field.SqlType switch
        {
            48=>units>=byte.MinValue&&units<=byte.MaxValue,
            52=>units>=short.MinValue&&units<=short.MaxValue,
            56=>units>=int.MinValue&&units<=int.MaxValue,
            127=>units>=long.MinValue&&units<=long.MaxValue,
            106 or 108=>BigInteger.Abs(units)<Pow10(field.Precision),
            _=>false
        };
        return valid?units:throw Denied();
    }

    private static string? Percent(NumericStats a,NumericStats b)
        =>b.Count==0||b.Sum.IsZero?null:
            Format(RoundRatio(a.Sum*Pow10(b.Scale+8),b.Sum*Pow10(a.Scale)),6);

    internal static BigInteger RoundRatio(BigInteger numerator,BigInteger denominator)
    {
        var sign=numerator.Sign*denominator.Sign;
        var q=BigInteger.DivRem(BigInteger.Abs(numerator),BigInteger.Abs(denominator),out var remainder);
        if(remainder*2>=BigInteger.Abs(denominator))q++;
        return sign<0?-q:q;
    }

    internal static string Format(BigInteger units,int scale)
    {
        var digits=BigInteger.Abs(units).ToString(Invariant).PadLeft(scale+1,'0');
        if(scale>0)digits=(digits[..^scale]+"."+digits[^scale..]).TrimEnd('0').TrimEnd('.');
        return units.Sign<0?"-"+digits:digits;
    }

    internal sealed class NumericStats(int scale)
    {
        public int Scale{get;}=scale;
        public long Count{get;private set;}
        public BigInteger Sum{get;private set;}
        public BigInteger Min{get;private set;}
        public BigInteger Max{get;private set;}
        public void Add(BigInteger value)
        {
            if(Count==0){Min=value;Max=value;}
            else{Min=BigInteger.Min(Min,value);Max=BigInteger.Max(Max,value);}
            Count=checked(Count+1);Sum+=value;
        }
    }
}
