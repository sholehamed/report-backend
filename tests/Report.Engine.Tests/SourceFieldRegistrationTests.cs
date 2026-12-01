using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Application.Core.Table_core.Commands;
using Domain.Entities;
using Xunit;

namespace Report.Engine.Tests;
public class SourceFieldRegistrationTests
{
    private static SqlSourceInfo Source() => new("Table","dbo","Employee",new[]{
        new SourceColumn{ColumnName="Id",DataType="int"},
        new SourceColumn{ColumnName="Name",DataType="nvarchar"},
        new SourceColumn{ColumnName="IsDeleted",DataType="bit"}
    });
    [Fact]
    public void RegistersSelectedFieldsWithPhysicalTypes()
    {
        var id=Guid.NewGuid();
        var result=SourceFieldRegistration.Prepare(id,Source(),new[]{new SourceFieldInput("Name","نام")},Array.Empty<Field>());
        var field=Assert.Single(result);
        Assert.Equal(id,field.TableGUID);
        Assert.Equal("Name",field.EnName);
        Assert.Equal("نام",field.Name);
        Assert.Equal("nvarchar",field.FieldType);
    }
    [Fact]
    public void UpdatesExistingFieldWithoutChangingGuidOrRemovingOtherFields()
    {
        var id=Guid.NewGuid();
        var existing=new Field{TableGUID=id,EnName="Name",Name="نام قبلی",FieldType="nvarchar"};
        var other=new Field{TableGUID=id,EnName="Id",Name="کلید",FieldType="int"};
        var fieldId=existing.GUID;
        var result=SourceFieldRegistration.Prepare(id,Source(),new[]{new SourceFieldInput("Name","نام جدید"),new SourceFieldInput("IsDeleted","حذف")},new[]{existing,other});
        Assert.Single(result);
        Assert.Equal(fieldId,existing.GUID);
        Assert.Equal("نام جدید",existing.Name);
        Assert.Equal("کلید",other.Name);
    }
    [Fact]
    public void RejectsInvalidAndDuplicateColumnsBeforeChangingExisting()
    {
        var id=Guid.NewGuid();
        var existing=new Field{TableGUID=id,EnName="Name",Name="قدیمی",FieldType="nvarchar"};
        Assert.Throws<ServiceExeption>(()=>SourceFieldRegistration.Prepare(id,Source(),new[]{new SourceFieldInput("Name","جدید"),new SourceFieldInput("Missing","x")},new[]{existing}));
        Assert.Equal("قدیمی",existing.Name);
        Assert.Throws<ServiceExeption>(()=>SourceFieldRegistration.Prepare(id,Source(),new[]{new SourceFieldInput("Id","a"),new SourceFieldInput("Id","b")},Array.Empty<Field>()));
    }
}
