namespace Domain.Attributes;

[AttributeUsage(AttributeTargets.Class)]
public class ClassName : Attribute
{
    public ClassName(string Name, string columnName = "")
    {
        this.ColumnName = columnName;
        this.Name = Name;
    }
    public string ColumnName { get; set; }
    public string Name { get; private set; }
}