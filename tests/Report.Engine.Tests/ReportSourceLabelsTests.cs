using Application.Core.Report_core.Queries;
using Domain.Entities;
using Xunit;
namespace Report.Engine.Tests;
public class ReportSourceLabelsTests
{
    [Fact]
    public void RepeatedLookupUsesForeignKeyLabelsAndIndependentPaths()
    {
        var root=new Table{GUID=Guid.NewGuid(),Name="پرسنل",EnName="Personnel",KeyName="GUID"};
        var lookup=new Table{GUID=Guid.NewGuid(),Name="ثابت",EnName="Sabet",KeyName="GUID"};
        ReportTable Join(string key,string alias)=>new(){GUID=Guid.NewGuid(),ChildTableGUID=root.GUID,ParentTableGUID=lookup.GUID,ChildTableAlias=root.EnName,ParentTableAlias=alias,ChildColumnName=key,ParentColumnName="GUID",Level=2};
        var gender=Join("GenderGUID","Sabet");var employment=Join("EmploymentGUID","Sabet_1");var missing=Join("MarriageGUID","Sabet_2");
        var tables=new Dictionary<Guid,Table>{{root.GUID,root},{lookup.GUID,lookup}};
        var labels=ReportSourceLabels.Build(root,new[]{gender,employment,missing},tables,new[]{new SourceKeyLabel(root.GUID,"GenderGUID","جنسیت"),new SourceKeyLabel(root.GUID,"EmploymentGUID","نوع استخدام")});
        Assert.Equal("جنسیت (ثابت)",labels[gender.GUID].Label);
        Assert.Equal("نوع استخدام (ثابت)",labels[employment.GUID].Label);
        Assert.Contains("MarriageGUID",labels[missing.GUID].Path);
        Assert.NotEqual(labels[gender.GUID].Path,labels[employment.GUID].Path);
        Assert.Equal("Sabet_1",labels[employment.GUID].Alias);
        Assert.Equal("Sabet",gender.ParentTableAlias);
    }
    [Fact]
    public void ReverseAndNestedPathsUseTheCorrectKeyAndAnchor()
    {
        var root=new Table{GUID=Guid.NewGuid(),Name="واحد",EnName="Dept",KeyName="GUID"};
        var staff=new Table{GUID=Guid.NewGuid(),Name="پرسنل",EnName="Staff",KeyName="GUID"};
        var lookup=new Table{GUID=Guid.NewGuid(),Name="ثابت",EnName="Sabet",KeyName="GUID"};
        var reverse=new ReportTable{GUID=Guid.NewGuid(),ChildTableGUID=root.GUID,ParentTableGUID=staff.GUID,ChildTableAlias="Dept",ParentTableAlias="Staff",ChildColumnName="GUID",ParentColumnName="DeptGUID",Level=2};
        var nested=new ReportTable{GUID=Guid.NewGuid(),ChildTableGUID=staff.GUID,ParentTableGUID=lookup.GUID,ChildTableAlias="Staff",ParentTableAlias="Sabet",ChildColumnName="GenderGUID",ParentColumnName="GUID",Level=3};
        var labels=ReportSourceLabels.Build(root,new[]{nested,reverse},new Dictionary<Guid,Table>{{root.GUID,root},{staff.GUID,staff},{lookup.GUID,lookup}},new[]{new SourceKeyLabel(staff.GUID,"DeptGUID","واحد خدمت"),new SourceKeyLabel(staff.GUID,"GenderGUID","جنسیت")});
        Assert.Contains("واحد خدمت",labels[reverse.GUID].Label);
        Assert.StartsWith(labels[reverse.GUID].Path,labels[nested.GUID].Path);
        Assert.Contains("جنسیت",labels[nested.GUID].Path);
    }
}
