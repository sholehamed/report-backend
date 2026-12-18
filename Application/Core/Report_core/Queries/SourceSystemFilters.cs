using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public sealed record SourceFilterSettings(bool? EnableSoftDeleteFilter,string? SoftDeleteColumn,bool? EnableOrgLocationFilter,string? OrgLocationColumn)
{
    public static SourceFilterSettings From(Table table)=>new(table.EnableSoftDeleteFilter,table.SoftDeleteColumn,table.EnableOrgLocationFilter,table.OrgLocationColumn);
    public SourceFilterSettings Normalize(SqlSourceInfo source)
    {
        // Explicit settings are validated at registration, automatic mode retains legacy detection.
        var deleted=EnableSoftDeleteFilter==true?Resolve(source,true,SoftDeleteColumn,null,104,"حذف منطقی"):null;
        var org=EnableOrgLocationFilter==true?Resolve(source,true,OrgLocationColumn,null,36,"سازمان"):null;
        return new(EnableSoftDeleteFilter,deleted?.ColumnName,EnableOrgLocationFilter,org?.ColumnName);
    }
    public void Apply(Table table)
    {
        table.EnableSoftDeleteFilter=EnableSoftDeleteFilter;table.SoftDeleteColumn=SoftDeleteColumn;
        table.EnableOrgLocationFilter=EnableOrgLocationFilter;table.OrgLocationColumn=OrgLocationColumn;
    }
    public static SourceFilterSettings ForUpdate(Table existing,SourceFilterSettings requested,bool update)
        =>update?requested:From(existing);
    private static SourceColumn? Resolve(SqlSourceInfo source,bool? enabled,string? name,SourceColumn? fallback,int type,string purpose)
    {
        if(enabled==false)return null;
        SourceColumn? column;
        if(enabled==null)column=fallback;
        else
        {
            if(string.IsNullOrWhiteSpace(name)||name.Length>128)throw new ServiceExeption("ستون "+purpose+" را تعیین کنید.");
            column=source.Columns.FirstOrDefault(c=>c.ColumnName==name);
            if(column==null)
            {
                var matches=source.Columns.Where(c=>c.ColumnName.Equals(name,StringComparison.OrdinalIgnoreCase)).ToList();
                if(matches.Count==1)column=matches[0];
            }
            if(column==null)throw new ServiceExeption("ستون تنظیم‌شده برای "+purpose+" در منبع وجود ندارد.");
        }
        if(column!=null&&column.SystemTypeId!=type)throw new ServiceExeption("نوع ستون "+purpose+" معتبر نیست.");
        return column;
    }
    public ResolvedSourceFilters Resolve(SqlSourceInfo source)=>new(
        Resolve(source,EnableSoftDeleteFilter,SoftDeleteColumn,source.DeletedColumn,104,"حذف منطقی"),
        Resolve(source,EnableOrgLocationFilter,OrgLocationColumn,source.OrgColumn,36,"سازمان"));
}

public sealed record ResolvedSourceFilters(SourceColumn? Deleted,SourceColumn? Organization)
{
    public bool RequiresOrgLocation=>Organization!=null;
    // Custom-query execution requires the configured row policies. An explicit
    // administrator opt-out is valid; missing auto/active columns are not.
    public bool HasRequiredFilters(Table table)=>
        (Organization!=null||table.EnableOrgLocationFilter==false)&&
        (Deleted!=null||table.EnableSoftDeleteFilter==false);
    public IReadOnlyList<string> Predicates(string alias,int? compositionSlot=null)
    {
        if(compositionSlot.HasValue&&compositionSlot.Value is not (0 or 1))throw new ServiceExeption("شناسه منبع ترکیبی معتبر نیست.");
        var orgParameter=compositionSlot.HasValue?"source"+compositionSlot.Value+"Org":"CurrentOrgLocationGUID";
        var prefix=SqlSourceMetadata.Quote(alias)+".";
        var conditions=new List<string>();
        if(Deleted!=null)conditions.Add(prefix+SqlSourceMetadata.Quote(Deleted.ColumnName)+" = 0");
        if(Organization!=null)conditions.Add(prefix+SqlSourceMetadata.Quote(Organization.ColumnName)+" = @"+orgParameter);
        return conditions;
    }
}
