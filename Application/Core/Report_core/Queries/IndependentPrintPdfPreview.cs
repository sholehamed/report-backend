using Application.Common.Exceptions;
using System.Text.Json;

namespace Application.Core.Report_core.Queries;

public static class IndependentPrintPdfPreview
{
    private static ServiceExeption Denied()=>new("پیش‌نمایش چاپ گزارش در دسترس نیست.");

    // Reuse the production PDF presentation contract. Never treat a preview sample
    // as complete data. Full-data/group totals are omitted rather than recalculated.
    public static IndependentPdfDocument Build(IndependentLayoutPreview preview,IndependentPrintSettings? settings,
        CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(preview==null||preview.ReportGuid==Guid.Empty||preview.Preview.Guid!=preview.ReportGuid||
            preview.Preview.Datasets.Count is <1 or >8)throw Denied();
        if(settings!=null)_=IndependentPrintSettingsContract.Resolve(settings);
        var datasets=new List<IndependentExportDataset>();
        var indices=new Dictionary<(Guid Dataset,string Kind),int>();
        foreach(var d in preview.Preview.Datasets)
        {
            ct.ThrowIfCancellationRequested();
            if(d.Rows.Count>100||d.Columns.Count is <1 or >64||
                d.Rows.Any(r=>r.Count!=d.Columns.Count))throw Denied();
            var table=preview.Tables.SingleOrDefault(t=>t.Header.Layout.DatasetGuid==d.DatasetGuid);
            var ordinals=table==null?d.Columns.Select(c=>c.Ordinal).ToArray():
                table.Header.Layout.Columns.Select(c=>c.Field.Ordinal).ToArray();
            if(ordinals.Length==0||ordinals.Any(n=>n<1||n>d.Columns.Count||d.Columns[n-1].Ordinal!=n))
                throw Denied();
            var label=d.Label+(d.HasMore?" — نمونه داده (ردیف‌های بیشتر موجود است)":" — نمونه داده");
            if(table?.Footer is {Scope:not "visibleRows"})
            {
                label+=" — جمع کل و گروه‌ها فقط در خروجی کامل";
                table=table with{Footer=null,Grouping=null,Cells=Array.Empty<TableFooterValue>(),
                    Groups=Array.Empty<TableGroupSubtotal>()};
            }
            var columns=ordinals.Select(n=>d.Columns[n-1]).ToArray();
            var rows=d.Rows.Select(r=>(IReadOnlyList<string?>)ordinals.Select(n=>r[n-1]).ToArray()).ToArray();
            indices.Add((d.DatasetGuid,"table"),datasets.Count);
            datasets.Add(new(d.DatasetGuid,label,columns,rows,table,rows.Length));
            foreach(var formula in (preview.Expressions??Array.Empty<IndependentRenderedExpression>()).Where(e=>e.DatasetGuid==d.DatasetGuid))
            {
                var computed=IndependentExpressionExportPresentation.Section(Guid.NewGuid(),d.Label,formula.Scope,formula.Columns);
                var coverage=formula.Complete?" — محاسبه با کل داده مجاز":" — محاسبه با نمونه داده";
                if(formula.Scope=="row"&&formula.HasMore)coverage+=" (نمایش نمونه)";
                var byRow=formula.Scope=="row"?formula.Rows:new[]{formula.Values};
                if(formula.Scope=="row"&&byRow.Count!=rows.Length)throw Denied();
                var values=byRow.Select(r=>(IReadOnlyList<string?>)formula.Columns.Select(c=>
                    r.Single(v=>v.CellGuid==c.CellGuid).Value).ToArray()).ToArray();
                indices.Add((d.DatasetGuid,formula.Scope=="row"?"rowExpressions":"datasetExpressions"),datasets.Count);
                datasets.Add(new(computed.DatasetGuid,computed.Label+coverage,computed.Columns,values,null,values.Length)
                    {Calculated=true,ToneRules=computed.ToneRules});
            }
        }
        var snapshot=new IndependentExportSnapshot(preview.ReportGuid,
            "پیش‌نمایش چاپ — "+preview.Preview.Name,preview.RevisionGuid,datasets.AsReadOnly())
            {PrintSettings=settings};
        var document=IndependentReportPdfDocument.Build(snapshot,ct);
        if(preview.VisualLayout==null)return document;
        var printDatasets=document.Datasets.ToList();
        var pivotIndices=new Dictionary<Guid,int[]>();
        var flow=new List<IndependentPdfFlowBlock>();
        long repeatedBytes=0;
        var sizes=new Dictionary<int,int>();
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        foreach(var b in preview.VisualLayout.Blocks)
        {
            ct.ThrowIfCancellationRequested();
            switch(b.Kind)
            {
                case "text":case "signature":case "divider":case "spacer":case "pageBreak":
                    flow.Add(new(b.Kind,b.Text,b.TextStyle,b.Alignment,b.HeightMm));
                    break;
                case "table":case "rowExpressions":case "datasetExpressions":
                    if(!indices.TryGetValue((b.DatasetGuid!.Value,b.Kind),out var index))throw Denied();
                    AddData(new[]{index});
                    break;
                case "pivot":case "pivotChart":
                    var p=preview.VisualPivots?.SingleOrDefault(p=>p.Definition.DatasetGuid==b.DatasetGuid)??throw Denied();
                    if(b.Kind=="pivotChart")
                    {
                        flow.Add(new("chart",Chart:IndependentPrintVisualChart.Build(p,b)));
                        break;
                    }
                    var id=b.DatasetGuid!.Value;
                    if(!pivotIndices.TryGetValue(id,out var bandIndices))
                    {
                        var bands=IndependentPivotPdf.Build(new(preview.ReportGuid,preview.RevisionGuid??throw Denied(),p.Result),settings,ct).Datasets;
                        bandIndices=Enumerable.Range(printDatasets.Count,bands.Count).ToArray();
                        printDatasets.AddRange(bands);pivotIndices.Add(id,bandIndices);
                    }
                    AddData(bandIndices);
                    break;
                default:throw Denied();
            }
        }
        void AddData(int[] blockIndices)
        {
            foreach(var index in blockIndices)
            {
                if(!sizes.TryGetValue(index,out var size))
                {
                    size=JsonSerializer.SerializeToUtf8Bytes(printDatasets[index],json).Length;sizes.Add(index,size);
                }
                repeatedBytes+=size;if(repeatedBytes>24_000_000)throw Denied();
            }
            flow.Add(new("data",DatasetIndices:blockIndices));
        }
        var result=document with{Datasets=printDatasets.AsReadOnly(),Flow=flow.AsReadOnly(),SampleOnly=true};
        if(JsonSerializer.SerializeToUtf8Bytes(result,json).Length>24_000_000)throw Denied();
        return result;
    }
}
