namespace Application.Core.Report_core.Queries;

public static class ReportOutputVisibility
{
    // Keep definition IDs, labels, ordering and repeated expressions. Never mutate the saved document.
    public static List<OutputColumnDefinition> Select(IEnumerable<OutputColumnDefinition> columns,IEnumerable<Guid> allowedReportFields)
    {
        var allowed=allowedReportFields.ToHashSet();
        return columns.Where(c=>ReportFormulaSql.Dependencies(c).All(allowed.Contains)).ToList();
    }

    public static bool ChartVisible(ChartDefinition chart,IReadOnlyCollection<Guid> visibleOutputIds,LegacyPivotRequest? pivot=null)
        => chart.PivotMeasureGuid.HasValue
            ? pivot!=null&&pivot.Measures.Any(m=>m.MeasureGuid==chart.PivotMeasureGuid)
                &&pivot.RowOutputGuids.Concat(pivot.ColumnOutputGuids).All(visibleOutputIds.Contains)
                &&pivot.Measures.All(m=>!m.ValueOutputGuid.HasValue||visibleOutputIds.Contains(m.ValueOutputGuid.Value))
            : (!chart.DimensionGuid.HasValue||visibleOutputIds.Contains(chart.DimensionGuid.Value))
            && chart.MeasureGuids.All(visibleOutputIds.Contains);
}
