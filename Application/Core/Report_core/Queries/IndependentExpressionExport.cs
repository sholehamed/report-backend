using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// Private presentation-only description of an extra computed section.
// Not a report dataset identity, binding catalog, SQL source, or request DTO.
public sealed record IndependentExpressionToneRule(int Target,int Condition,string Tone,bool WholeRow);
public sealed class IndependentExpressionExport
{
    internal IndependentExpressionExport(IndependentStreamingDataset dataset,
        Func<long,IndependentDatasetRead,Func<IReadOnlyList<string?>,CancellationToken,ValueTask>,CancellationToken,Task<long>> render)
    {Dataset=dataset;Render=render;}
    public IndependentStreamingDataset Dataset{get;}
    public Func<long,IndependentDatasetRead,Func<IReadOnlyList<string?>,CancellationToken,ValueTask>,CancellationToken,Task<long>> Render{get;}
}

public static class IndependentExpressionExportPresentation
{
    private static ServiceExeption Denied()=>new("ساخت بخش فرمول‌های خروجی گزارش امکان‌پذیر نیست.");
    public const int MaxSections=24;
    internal static IndependentStreamingDataset Section(Guid id,string label,string scope,
        IReadOnlyList<IndependentRenderedExpressionColumn> columns)
    {
        if(id==Guid.Empty||scope is not ("row" or "dataset")||columns.Count is <1 or >64||
            columns.Select(c=>c.CellGuid).Distinct().Count()!=columns.Count)throw Denied();
        var fields=columns.Select((c,i)=>c.ValueType switch{
            "number"=>new CustomQueryVerifiedColumn(i+1,c.Label,106,"decimal",17,38,6,true),
            "boolean"=>new CustomQueryVerifiedColumn(i+1,c.Label,231,"nvarchar",10,0,0,true),
            "text"=>new CustomQueryVerifiedColumn(i+1,c.Label,231,"nvarchar",8192,0,0,true),
            _=>throw Denied()
        }).ToArray();
        var rules=new List<IndependentExpressionToneRule>();
        for(var i=0;i<columns.Count;i++)
        {
            if(columns[i].ConditionalFormat is not { } f)continue;
            var condition=Array.FindIndex(columns.ToArray(),c=>c.CellGuid==f.ConditionCellGuid&&c.ValueType=="boolean");
            if(condition<0)throw Denied();
            rules.Add(new(i,condition,f.Tone,f.WholeRow));
        }
        ValidateRules(rules,fields.Length);
        return new(id,label+(scope=="row"?" — فرمول‌های ردیفی":" — فرمول‌های مجموعه داده"),
            Array.AsReadOnly(fields)){Calculated=true,ToneRules=rules.AsReadOnly()};
    }
    internal static IReadOnlyList<IndependentRenderedExpressionColumn> Columns(LayoutExpressionProgram program)
        =>Array.AsReadOnly(program.Definitions.Select(d=>new IndependentRenderedExpressionColumn(d.CellGuid,d.Label,d.ValueType)
            {ConditionalFormat=d.ConditionalFormat}).ToArray());

    public static void ValidateRules(IReadOnlyList<IndependentExpressionToneRule>? rules,int width)
    {
        if(rules==null)return;
        if(rules.Count>width||rules.Count(r=>r.WholeRow)>1||rules.Select(r=>r.Target).Distinct().Count()!=rules.Count||
            rules.Any(r=>r.Target<0||r.Target>=width||r.Condition<0||r.Condition>=width||
                r.Tone is not ("positive" or "warning" or "negative" or "emphasis")))throw Denied();
    }
    public static string? Tone(IReadOnlyList<IndependentExpressionToneRule>? rules,IReadOnlyList<string?> row,int column)
    {
        if(rules==null||rules.Count==0)return null;
        var cell=rules.FirstOrDefault(r=>!r.WholeRow&&r.Target==column&&row[r.Condition]=="true");
        return (cell??rules.FirstOrDefault(r=>r.WholeRow&&row[r.Condition]=="true"))?.Tone;
    }
    public static int ExcelStyle(string? tone,int normal)=>tone switch{
        null=>normal,"positive"=>6,"warning"=>7,"negative"=>8,"emphasis"=>9,_=>throw Denied()
    };
}
