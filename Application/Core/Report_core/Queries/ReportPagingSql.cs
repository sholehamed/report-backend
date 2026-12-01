namespace Application.Core.Report_core.Queries;

// The existing result contract includes rn. Explicit user-defined sorting is a separate increment.
public static class ReportPagingSql
{
    public static string BuildBatch(string selectSql)
    {
        if (string.IsNullOrWhiteSpace(selectSql))
            throw new ArgumentException("Report query is empty.", nameof(selectSql));
        var sql = selectSql.Trim().TrimEnd(';');
        return $"""
            SELECT COUNT(*) FROM (
            {sql}
            ) AS [report_count];
            SELECT ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS rn, [report_rows].*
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
