using Application.Common.Exceptions;
using System.Text.Json.Serialization;

namespace Application.Core.Report_core.Queries;

// Ordered flow draft. Block references are presentation-only dataset IDs, not
// SQL, executable expressions, external resources or user-supplied schema.
public sealed record IndependentVisualLayout(int ContractVersion,IReadOnlyList<IndependentVisualBlock> Blocks);
public sealed record IndependentVisualBlock(Guid BlockGuid,string Kind,Guid? DatasetGuid=null,
    string? Text=null,string? TextStyle=null,string? Alignment=null,int? HeightMm=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] Guid? MeasureGuid=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ChartMode=null);

public static class IndependentVisualLayoutContract
{
    public const int Version=1;
    public const int MaxBlocks=64;
    public const int MaxTextLength=2000;
    public const int MaxTotalTextLength=24000;
    private static ServiceExeption Denied()=>new("چیدمان بصری گزارش معتبر نیست.");

    public static IndependentVisualLayout Freeze(IndependentReportDesignDto report,IndependentVisualLayout visual)
    {
        if(report==null||visual==null||visual.ContractVersion!=Version||visual.Blocks==null||
            visual.Blocks.Count is <1 or >MaxBlocks)throw Denied();
        var ids=new HashSet<Guid>();
        var datasets=report.Identity.Manifest.Datasets.Select(d=>d.DatasetGuid).ToHashSet();
        var verified=report.Schemas.Select(s=>s.DatasetGuid).ToHashSet();
        var blocks=new List<IndependentVisualBlock>(visual.Blocks.Count);
        var textLength=0;
        foreach(var b in visual.Blocks)
        {
            if(b==null||b.BlockGuid==Guid.Empty||!ids.Add(b.BlockGuid))throw Denied();
            if(b.Kind!="pivotChart"&&(b.MeasureGuid!=null||b.ChartMode!=null))throw Denied();
            string? text=null;
            switch(b.Kind)
            {
                case "text":
                case "signature":
                    if(b.DatasetGuid!=null||b.HeightMm!=null||b.Text==null||
                        b.Text.Length>MaxTextLength||b.Text.Any(c=>char.IsControl(c)&&c is not ('\n' or '\r' or '\t'))||
                        b.TextStyle is not ("title" or "body")||b.Alignment is not ("start" or "center" or "end")||
                        (b.Kind=="signature"&&b.TextStyle!="body"))throw Denied();
                    text=b.Text.Trim().Replace("\r\n","\n").Replace('\r','\n');
                    if(text.Length==0||(textLength+=text.Length)>MaxTotalTextLength)throw Denied();
                    break;
                case "pivotChart":
                    if(!b.MeasureGuid.HasValue||b.MeasureGuid==Guid.Empty||b.ChartMode is not ("grouped" or "stacked"))throw Denied();
                    goto case "table";
                case "pivot":
                case "rowExpressions":
                case "datasetExpressions":
                case "table":
                    if(!b.DatasetGuid.HasValue||!datasets.Contains(b.DatasetGuid.Value)||!verified.Contains(b.DatasetGuid.Value)||
                        b.Text!=null||b.TextStyle!=null||b.Alignment!=null||b.HeightMm!=null)throw Denied();
                    break;
                case "spacer":
                    if(b.DatasetGuid!=null||b.Text!=null||b.TextStyle!=null||b.Alignment!=null||
                        !b.HeightMm.HasValue||b.HeightMm.Value is <4 or >120)throw Denied();
                    break;
                case "divider":
                case "pageBreak":
                    if(b.DatasetGuid!=null||b.Text!=null||b.TextStyle!=null||b.Alignment!=null||b.HeightMm!=null)throw Denied();
                    break;
                default:throw Denied();
            }
            blocks.Add(b with{Text=text});
        }
        return new(Version,blocks.AsReadOnly());
    }

    // Only explicit visual saves require a complete reference set. Legacy editors
    // may remove Pivot/program definitions; retain the orphaned draft block so its
    // author can repair/remove it without breaking the existing editing paths.
    internal static void RequireSources(IndependentLayoutDocument document)
    {
        foreach(var b in document.VisualLayout?.Blocks??Array.Empty<IndependentVisualBlock>())
        {
            if(b.Kind is "pivot" or "pivotChart")
            {
                var pivot=document.Pivots?.SingleOrDefault(p=>p.DatasetGuid==b.DatasetGuid)??throw Denied();
                if(b.Kind=="pivotChart")
                {
                    var measure=pivot.Measures.SingleOrDefault(m=>m.MeasureGuid==b.MeasureGuid)??throw Denied();
                    if(b.ChartMode=="stacked"&&measure.Operation is not ("countRows" or "count" or "sum"))throw Denied();
                }
            }
            else if(b.Kind is "rowExpressions" or "datasetExpressions")
            {
                var scope=b.Kind=="rowExpressions"?"row":"dataset";
                if(document.Expressions?.Any(p=>p.DatasetGuid==b.DatasetGuid&&p.Scope==scope)!=true)throw Denied();
            }
        }
    }

}
