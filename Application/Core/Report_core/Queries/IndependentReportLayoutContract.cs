using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public sealed record IndependentTableDesign(ReportTableLayout Table,ReportTableFooter? Footer=null,TableGrouping? Grouping=null);
public sealed record IndependentLayoutDocument(int ContractVersion,IReadOnlyList<IndependentTableDesign> Tables)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IndependentPrintSettings? PrintSettings {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ReportAdvancedPivotDefinition>? Pivots {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<LayoutExpressionProgram>? Expressions {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IndependentVisualLayout? VisualLayout {get;init;}
}

public static class IndependentReportLayoutContract
{
    public const int Version=1;
    private static ServiceExeption Denied()=>new("ساختار طراحی جدول گزارش معتبر نیست.");

    // The caller must pass the freshly verified saved report, never a client-provided schema.
    public static IndependentLayoutDocument Freeze(IndependentReportDesignDto report,IndependentLayoutDocument document)
    {
        if(report==null||document==null||document.ContractVersion!=Version||document.Tables==null||
            document.Tables.Count>IndependentDatasetContract.MaxDatasets)throw Denied();
        var tableIds=new HashSet<Guid>();
        var datasets=new HashSet<Guid>();
        var result=new List<IndependentTableDesign>(document.Tables.Count);
        foreach(var item in document.Tables)
        {
            if(item==null||item.Table==null||!tableIds.Add(item.Table.TableGuid)||!datasets.Add(item.Table.DatasetGuid)||
                !report.Identity.Manifest.Datasets.Any(d=>d.DatasetGuid==item.Table.DatasetGuid))throw Denied();
            var schema=report.Schemas.SingleOrDefault(s=>s.DatasetGuid==item.Table.DatasetGuid)??throw Denied();
            var table=ReportTableLayoutContract.Compile(item.Table,schema).Layout;
            var footer=item.Footer;
            TableGrouping? grouping=null;
            if(footer!=null)
            {
                if(footer.Scope=="group")
                {
                    if(item.Grouping==null||footer.GroupGuid!=item.Grouping.GroupingGuid)throw Denied();
                    grouping=ReportTableGroupingContract.Freeze(table,schema,item.Grouping);
                }
                else if(item.Grouping!=null)throw Denied();
                footer=ReportTableFooterContract.Evaluate(table,schema,footer,
                    new TableFooterSnapshot(table.DatasetGuid,footer.Scope,grouping?.GroupingGuid,true,Array.Empty<IReadOnlyList<string?>>())).Footer;
            }
            else if(item.Grouping!=null)throw Denied();
            result.Add(new(table,footer,grouping));
        }
        var pivots=new List<ReportAdvancedPivotDefinition>();
        if(document.Pivots!=null)
        {
            if(document.Pivots.Count>IndependentDatasetContract.MaxDatasets)throw Denied();
            var pivotDatasets=new HashSet<Guid>();
            foreach(var pivot in document.Pivots)
            {
                if(pivot==null||!pivotDatasets.Add(pivot.DatasetGuid)||
                    !report.Identity.Manifest.Datasets.Any(d=>d.DatasetGuid==pivot.DatasetGuid))throw Denied();
                var schema=report.Schemas.SingleOrDefault(s=>s.DatasetGuid==pivot.DatasetGuid)??throw Denied();
                pivots.Add(ReportAdvancedPivotContract.Freeze(schema,pivot));
            }
        }
        // One independent program per dataset and scope. No cross-program references.
        var expressions=new List<LayoutExpressionProgram>();
        if(document.Expressions!=null)
        {
            if(document.Expressions.Count>2*IndependentDatasetContract.MaxDatasets)throw Denied();
            var scopes=new HashSet<(Guid Dataset,string Scope)>();
            var cells=new HashSet<Guid>();
            foreach(var program in document.Expressions)
            {
                if(program==null||!scopes.Add((program.DatasetGuid,program.Scope)))throw Denied();
                var frozen=ReportLayoutExpressionBindingContract.Compile(report,program).Program;
                foreach(var cell in frozen.Definitions)
                    if(!cells.Add(cell.CellGuid)||cells.Count>256)throw Denied();
                expressions.Add(frozen);
            }
        }
        return new(Version,result.AsReadOnly()){PrintSettings=document.PrintSettings==null?null:
            IndependentPrintSettingsContract.Resolve(document.PrintSettings).Settings,
            Pivots=pivots.Count==0?null:pivots.AsReadOnly(),
            Expressions=expressions.Count==0?null:expressions.AsReadOnly(),
            VisualLayout=document.VisualLayout==null?null:IndependentVisualLayoutContract.Freeze(report,document.VisualLayout)};
    }
}
