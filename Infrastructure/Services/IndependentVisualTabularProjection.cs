using System.Globalization;
using System.Text.Json;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

// A visual flow projects into ordered files or sheets, not physical pages.
internal sealed class IndependentVisualTabularProjection
{
    private readonly IndependentSpooledReport snapshot;
    private readonly IConfiguration configuration;
    private readonly bool? flag;
    private readonly bool requiresPivot,requiresExpressions;
    private readonly Dictionary<Guid,IndependentRenderedPivot> pivots=new();
    public IndependentVisualLayout? Visual {get;}
    public IndependentVisualTabularProjection(IndependentSpooledReport snapshot,IConfiguration configuration)
    {
        this.snapshot=snapshot;this.configuration=configuration;
        var layout=snapshot.Report.Layout;
        if(layout?.VisualLayout==null)return;
        flag=configuration.GetValue<bool>("Report:EnableIndependentVisualLayout");
        if(flag!=true)return;
        Visual=layout.VisualLayout;
        if(snapshot.Report.RevisionGuid==null||snapshot.Report.RevisionGuid==Guid.Empty||
            Visual.ContractVersion!=IndependentVisualLayoutContract.Version||
            Visual.Blocks.Count is <1 or >IndependentVisualLayoutContract.MaxBlocks)
            throw IndependentExportRowSpoolStorage.Denied();
        IndependentVisualLayoutContract.RequireSources(layout);
        requiresPivot=Visual.Blocks.Any(b=>b.Kind is "pivot" or "pivotChart");
        requiresExpressions=Visual.Blocks.Any(b=>b.Kind is "rowExpressions" or "datasetExpressions");
        Check();
    }

    public void Check()
    {
        if(flag.HasValue&&flag!=configuration.GetValue<bool>("Report:EnableIndependentVisualLayout")||
            requiresPivot&&
                !configuration.GetValue<bool>("Report:EnableIndependentPivotPreview")||
            requiresExpressions&&
                !configuration.GetValue<bool>("Report:EnableIndependentLayoutExpressions"))
            throw IndependentExportRowSpoolStorage.Denied();
    }

    public sealed record Entry(IndependentSpooledDataset? Data,IndependentVisualBlock? Block);
    public IEnumerable<Entry> Ordered()
    {
        if(Visual==null)
        {
            foreach(var d in snapshot.Datasets)yield return new(d,null);
            yield break;
        }
        foreach(var b in Visual.Blocks)
        {
            Check();
            switch(b.Kind)
            {
                case "table":case "rowExpressions":case "datasetExpressions":
                    var d=snapshot.Datasets.SingleOrDefault(x=>b.Kind=="table"?
                        !x.Dataset.Calculated&&x.Dataset.DatasetGuid==b.DatasetGuid:
                        x.Dataset.Calculated&&x.Dataset.SourceDatasetGuid==b.DatasetGuid&&
                        x.Dataset.ExpressionScope==(b.Kind=="rowExpressions"?"row":"dataset"))
                        ??throw IndependentExportRowSpoolStorage.Denied();
                    yield return new(d,b);break;
                case "text":case "signature":case "divider":case "spacer":case "pageBreak":
                case "pivot":case "pivotChart":
                    yield return new(null,b);break;
                default:throw IndependentExportRowSpoolStorage.Denied();
            }
        }
    }

    public async Task Prepare(CancellationToken ct)
    {
        if(Visual==null)return;
        long bytes=0;
        foreach(var id in Visual.Blocks.Where(b=>b.Kind is "pivot" or "pivotChart").Select(b=>b.DatasetGuid!.Value).Distinct())
        {
            Check();ct.ThrowIfCancellationRequested();
            var source=snapshot.Datasets.SingleOrDefault(d=>!d.Dataset.Calculated&&d.Dataset.DatasetGuid==id)
                ??throw IndependentExportRowSpoolStorage.Denied();
            var def=snapshot.Report.Layout!.Pivots!.Single(p=>p.DatasetGuid==id);
            var result=await ReportAdvancedPivotContract.EvaluateStreaming(new(id,source.Dataset.Columns),
                def,source.Rows.Rows,source.Rows.Replay,ct);
            bytes+=JsonSerializer.SerializeToUtf8Bytes(result).LongLength;
            if(bytes>16_000_000)throw IndependentExportRowSpoolStorage.Denied();
            pivots.Add(id,new(def,result));
        }
        Check();
    }

    // Only bounded Pivot/chart/static cells are buffered; tables/formulas always replay the spool.
    public sealed record Matrix(string Label,string Kind,IReadOnlyList<string?[]> Rows,int HeaderRows,int NumericFrom,int Measures=0);
    public static string Kind(string kind)=>kind switch
    {
        "table"=>"جدول","rowExpressions"=>"فرمول ردیف","datasetExpressions"=>"فرمول مجموعه",
        "pivot"=>"جدول متقاطع","pivotChart"=>"داده نمودار","text"=>"متن","signature"=>"امضا",
        "divider"=>"جداکننده","spacer"=>"فاصله","pageBreak"=>"شکست صفحه",_=>throw IndependentExportRowSpoolStorage.Denied()
    };
    public Matrix Materialize(IndependentVisualBlock block,CancellationToken ct)
    {
        Check();ct.ThrowIfCancellationRequested();
        var kind=Kind(block.Kind);
        if(block.Kind=="pivot")
        {
            var result=pivots[block.DatasetGuid!.Value].Result;
            var rows=new List<string?[]>();
            IndependentPivotMatrix.Visit(new(snapshot.Report.ReportGuid,snapshot.Report.RevisionGuid!.Value,result),rows.Add,ct);
            return new(kind,kind,rows,2,2,result.Measures.Count);
        }
        if(block.Kind=="pivotChart")
        {
            var chart=IndependentPrintVisualChart.Build(pivots[block.DatasetGuid!.Value],block);
            var width=chart.Series.Count+1;
            var meta=new string?[width];
            meta[0]=chart.Title+" | "+(chart.Mode=="stacked"?"انباشته":"گروهی")+
                " | تعداد ردیف مبنا: "+chart.SourceRows.ToString(CultureInfo.InvariantCulture)+
                (chart.Partial?" | نمایش بخشی از دسته‌ها (حداکثر ۸×۶)":"");
            var rows=new List<string?[]>{meta,new[]{"گروه"}.Concat(chart.Series.Select(s=>s.Label)).ToArray()};
            for(var i=0;i<chart.Labels.Count;i++)
                rows.Add(new[]{chart.Labels[i]}.Concat(chart.Series.Select(s=>s.Values[i])).ToArray());
            return new(chart.Title,kind,rows,2,1);
        }
        var detail=block.Kind=="spacer"?block.HeightMm?.ToString(CultureInfo.InvariantCulture)+" mm":block.Text??kind;
        return new(kind,kind,new string?[][]{new[]{kind},new[]{detail}},1,int.MaxValue);
    }
}
