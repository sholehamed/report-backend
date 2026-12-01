using Ardalis.GuardClauses;
using Domain.Attributes;
using Microsoft.EntityFrameworkCore;

namespace Domain.Entities;

[ClassName("گروه شرط")]
public class ConditionGroup:BaseEntity
{
    [PropConfig("گزارش")]  public Guid ReportGUID { get; set; }
    [PropConfig("گروه پدر")] public Guid? PConditionGroupGUID { get; set; }
    
    [PropConfig("فیلد جهت مقایسه")] public Guid? TargetFieldGUID { get; set; }
    
    [PropConfig("رکورد از نوع گروه شرط می باشد")] public bool IsGroup { get; set; }
    
    [PropConfig("نوع مقایسه")] public Guid? OperatorGUID { get; set; }
    
    [PropConfig("مقدار جهت مقایسه")] public string? TargetValue { get; set; }
    [PropConfig("نوع ترکیب شرط")] public int ConditionCombinationType { get; set; }
    [PropConfig("مسیر", AddToDTO: false, MaxLenght: 128, IsUnique: true)] public string Path { get; set; }
    [PropConfig("سطح", AddToDTO: false, HasIndex: true)] public int Level { get; set; }
    [PropConfig("کد", IsUnique = true, AddToDTO = false)] public int Gkey { get; set; }
    
    public virtual Operator? Operator { get; set; } = null!;
    public virtual ReportField? TargetField { get; set; } = null!;
    public virtual Report Report { get; set; } = null!;
    public virtual ConditionGroup? PConditionGroup { get; set; } = null!;
    public virtual ICollection<ConditionGroup> ConditionGroups { get; set; } = new List<ConditionGroup>();
    public override async Task OnAdd(DbContext Context)
    {
        await SetGkey(Context);
        await SetPath(Context);
    }


    public override async Task OnModified(DbContext Context)
    {
        await SetPath(Context);
    }

    private async Task SetGkey(DbContext Context)
    {
        var MaxGkey = 0;
        try
        {
            MaxGkey = Context.Set<ConditionGroup>().IgnoreQueryFilters().Max(a => a.Gkey);
        }
        catch (Exception e)
        {
        }

        MaxGkey++;

        Gkey = MaxGkey;
    }

    private async Task SetPath(DbContext Context)
    {
        ConditionGroup? PConditionGroup;
        if (PConditionGroupGUID == null)
        {
            Path = "/" + Gkey + "/";
        }
        else
        {
            PConditionGroup = Context.Set<ConditionGroup>().IgnoreQueryFilters().First(a => a.GUID == PConditionGroupGUID);
            Guard.Against.NotFound((Guid)PConditionGroupGUID, PConditionGroup);
            Path = PConditionGroup.Path + Gkey + "/";
            ReportGUID = PConditionGroup.ReportGUID;
        }
        Level = Path.Count(c => c == '/') - 1;
    }
}