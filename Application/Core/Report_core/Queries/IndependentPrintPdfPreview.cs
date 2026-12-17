using Application.Common.Exceptions;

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
                datasets.Add(new(computed.DatasetGuid,computed.Label+coverage,computed.Columns,values,null,values.Length)
                    {Calculated=true,ToneRules=computed.ToneRules});
            }
        }
        var snapshot=new IndependentExportSnapshot(preview.ReportGuid,
            "پیش‌نمایش چاپ — "+preview.Preview.Name,preview.RevisionGuid,datasets.AsReadOnly())
            {PrintSettings=settings};
        return IndependentReportPdfDocument.Build(snapshot,ct);
    }
}
