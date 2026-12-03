using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public static class ReportConditionSql
{
    // Only the previously advertised system expressions are executable; ordinary values are parameters.
    public static string Build(string field, int op, string? raw, List<DapperParam> parameters)
    {
        var operation = op switch {1=>"=",2=>"<>",3=>">",4=>"<",5=>">=",6=>"<=",7 or 8 or 9=>"LIKE",_=>throw new ServiceExeption("عملگر شرط معتبر نیست.")};
        var value = raw ?? "";
        if (op <= 6)
        {
            var trimmed = value.Trim();
            if (trimmed.Equals("GETDATE()",StringComparison.OrdinalIgnoreCase)) return $"{field} {operation} GETDATE()";
            if (trimmed.Equals("@UserGUID",StringComparison.OrdinalIgnoreCase)) return $"{field} {operation} @UserGUID";
            if (trimmed.Equals("@Username",StringComparison.OrdinalIgnoreCase)) return $"{field} {operation} @Username";
            if (trimmed.Equals("@UserRoleGUID",StringComparison.OrdinalIgnoreCase))
                throw new ServiceExeption("شناسه GUID نقش جاری هنوز از Identity قابل دریافت نیست.");
            if (trimmed.Equals("NULL",StringComparison.OrdinalIgnoreCase) && op is 1 or 2)
                return field + (op == 1 ? " IS NULL" : " IS NOT NULL");
            // Backward compatibility for stored SQL string literals.
            if (trimmed.StartsWith("N'",StringComparison.OrdinalIgnoreCase) && trimmed.EndsWith("'") && trimmed.Length >= 3)
                value = trimmed[2..^1].Replace("''","'");
            else if (trimmed.StartsWith("'") && trimmed.EndsWith("'") && trimmed.Length >= 2)
                value = trimmed[1..^1].Replace("''","'");
        }
        else value = op switch {7=>value+"%",8=>"%"+value,_=>"%"+value+"%"};
        var parameter = "reportCondition" + parameters.Count;
        parameters.Add(new DapperParam(parameter,value));
        return $"{field} {operation} @{parameter}";
    }
}
