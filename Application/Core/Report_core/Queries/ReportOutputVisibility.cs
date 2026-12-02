namespace Application.Core.Report_core.Queries;

public static class ReportOutputVisibility
{
    // Keep definition IDs, labels, ordering and repeated expressions. Never mutate the saved document.
    public static List<OutputColumnDefinition> Select(IEnumerable<OutputColumnDefinition> columns,IEnumerable<Guid> allowedReportFields)
    {
        var allowed=allowedReportFields.ToHashSet();
        return columns.Where(c=>allowed.Contains(c.ReportFieldGuid)).ToList();
    }

    public static bool ChartVisible(ChartDefinition chart,IReadOnlyCollection<Guid> visibleOutputIds)
        => (!chart.DimensionGuid.HasValue||visibleOutputIds.Contains(chart.DimensionGuid.Value))
            && chart.MeasureGuids.All(visibleOutputIds.Contains);
}
