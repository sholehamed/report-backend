using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// Use the exact rows already resolved and authorized by the PDF query.
// Never query physical sources, recalculate aggregates or expose hidden chart definitions.
public static class ReportPdfCharts
{
    public static IReadOnlyList<ChartData> ProjectOrdinary(string? json,IReadOnlyList<TableConfig> columns,IReadOnlyList<object?[]> rows)
    {
        var charts=ChartDocument.Read(json);
        var visible=columns.Select(c=>c.OutputGuid).ToHashSet();
        var permitted=charts.Where(c=>c!=null&&!c.PivotMeasureGuid.HasValue&&c.MeasureGuids!=null&&ReportOutputVisibility.ChartVisible(c,visible)).ToArray();
        if(permitted.Length==0)return Array.Empty<ChartData>();
        var records=rows.Select(row=>(object)columns.Select((c,i)=>(c.Name,Value:row[i])).ToDictionary(x=>x.Name,x=>x.Value!)).ToArray();
        var result=new List<ChartData>();
        foreach(var chart in permitted)
        {
            try{result.Add(ChartDocument.Build(chart,columns,records));}
            catch(ServiceExeption e){result.Add(new(chart,Array.Empty<string>(),Array.Empty<ChartSeries>(),e.Message));}
        }
        return result;
    }
}
