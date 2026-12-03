using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;

namespace Application.Core.Table_core.Commands;

public sealed record SourceFieldInput(string ColumnName, string Label);

public static class SourceFieldRegistration
{
    // The client selects columns and labels only; physical names/types come from SQL Server.
    public static List<Field> Prepare(Guid tableId, SqlSourceInfo source,
        IReadOnlyList<SourceFieldInput>? inputs, IReadOnlyList<Field> existing)
    {
        var added = new List<Field>();
        if (inputs == null) return added; // old clients retain their current behavior
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var changes = new List<(SourceColumn Column, string Label, Field? Existing)>();
        foreach (var item in inputs)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.ColumnName) || !seen.Add(item.ColumnName))
                throw new ServiceExeption("ستون تکراری یا نامعتبر است.");
            var physical = source.Columns.SingleOrDefault(c => c.ColumnName == item.ColumnName);
            if (physical == null) throw new ServiceExeption("ستون انتخاب شده در منبع وجود ندارد.");
            var label = item.Label?.Trim();
            if (string.IsNullOrWhiteSpace(label) || label.Length > 256)
                throw new ServiceExeption("عنوان ستون باید بین ۱ تا ۲۵۶ کاراکتر باشد.");
            var matches = existing.Where(f => f.EnName == physical.ColumnName).ToList();
            if (matches.Count > 1) throw new ServiceExeption("برای یک ستون چند فیلد ثبت شده است؛ ابتدا موارد تکراری را بررسی کنید.");
            changes.Add((physical,label,matches.SingleOrDefault()));
        }
        // Validate every selection before modifying tracked entities.
        foreach (var change in changes)
        {
            if (change.Existing is { } field)
            {
                field.Name = change.Label;
                field.FieldType = change.Column.DataType;
            }
            else added.Add(new Field {TableGUID=tableId,Name=change.Label,EnName=change.Column.ColumnName,FieldType=change.Column.DataType});
        }
        return added;
    }

    public static async Task ValidateCategory(IApplicationDbContext db, Guid category, CancellationToken ct)
    {
        if (category == Guid.Empty || !await db.ReportCategory.AnyAsync(x => x.GUID == category && !x.IsDelete, ct))
            throw new ServiceExeption("دسته بندی معتبر انتخاب کنید.");
    }
}
