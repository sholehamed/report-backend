namespace Application.Core.Report_core.Queries;

// Count is independent of ordering; rows use the same compiled sort as other consumers.
public static class ReportPagingSql
{
    public static string BuildBatch(string selectSql,IReadOnlyList<ResultSort>? sort=null)
    {
        if (string.IsNullOrWhiteSpace(selectSql))
            throw new ArgumentException("Report query is empty.", nameof(selectSql));
        var sql = selectSql.Trim().TrimEnd(';');
        var order=ReportResultRules.OrderBy(sort,"report_rows");
        if(order.Length==0)order="(SELECT NULL)";
        return $"""
            SELECT COUNT(*) FROM (
            {sql}
            ) AS [report_count];
            SELECT ROW_NUMBER() OVER (ORDER BY {order}) AS rn, [report_rows].*
            FROM (
            {sql}
            ) AS [report_rows]
            ORDER BY rn
            OFFSET @reportOffset ROWS FETCH NEXT @reportPageSize ROWS ONLY;
            """;
    }

    public static long Offset(int pageNumber, int pageSize)
    {
        if (pageNumber < 1) throw new ArgumentOutOfRangeException(nameof(pageNumber));
        if (pageSize < 1) throw new ArgumentOutOfRangeException(nameof(pageSize));
        return ((long)pageNumber - 1) * pageSize;
    }
}
