using Application.Core.Report_core.Queries;
using Domain.Entities;
using System.Text.Json;
using Xunit;
namespace Report.Engine.Tests;
public class SemanticDesignerTests
{
    [Fact]
    public void PreviewRekeysLegacyColumnsWithoutLosingValues()
    {
        var id=Guid.NewGuid();
        var original=new ReportPreviewDto(new[]{new TableConfig{Name="Sabet_Title",PersianName="عنوان",OutputGuid=id}},new object[]{new Dictionary<string,object>{{"Sabet_Title","دوره"}}},1,1,25,1);
        var result=SemanticLabels.Preview(original);
        Assert.Equal(OutputColumnDocument.Alias(id),result.Columns[0].Name);
        Assert.Equal("دوره",((IDictionary<string,object?>)result.Data[0])[result.Columns[0].Name]);
        Assert.DoesNotContain("Sabet_Title",JsonSerializer.Serialize(result));
        Assert.Equal("Sabet_Title",original.Columns[0].Name);
    }
    [Fact]
    public void ReportNameIsTrimmedAndValidated()
    {
        Assert.Equal("گزارش پرسنل",Application.Core.Report_core.Commands.UpdateReport.UpdateReportCommandHandler.NormalizeName("  گزارش پرسنل  "));
        Assert.Throws<Application.Common.Exceptions.ServiceExeption>(()=>Application.Core.Report_core.Commands.UpdateReport.UpdateReportCommandHandler.NormalizeName("  "));
        Assert.Throws<Application.Common.Exceptions.ServiceExeption>(()=>Application.Core.Report_core.Commands.UpdateReport.UpdateReportCommandHandler.NormalizeName(new string('x',257)));
    }
    [Fact]
    public void RepeatedSourcesRetainIdentityWithoutPhysicalNames()
    {
        var root=new Table{GUID=Guid.NewGuid(),Name="پرسنل",EnName="RFD_Personel",KeyName="GUID"};
        var lookup=new Table{GUID=Guid.NewGuid(),Name="ثابت",EnName="tblERPSabet",KeyName="SabetID"};
        ReportTable Join(string key,string alias)=>new(){GUID=Guid.NewGuid(),ChildTableGUID=root.GUID,ParentTableGUID=lookup.GUID,ChildColumnName=key,ParentColumnName="SabetID",ChildTableAlias=root.EnName,ParentTableAlias=alias,Level=2};
        var gender=Join("GenderID","Sabet");var hire=Join("HireID","Sabet_1");
        OutputSourceField F(Guid? node,string label,string physical)=>new(Guid.NewGuid(),Guid.NewGuid(),node,"technical path",label,physical,"int",null,"technical alias");
        var fields=new[]{F(null,"جنسیت","GenderID"),F(null,"نوع استخدام","HireID"),F(gender.GUID,"عنوان","Title"),F(hire.GUID,"Title","Title")};
        var nodes=SemanticLabels.Graph(root,new[]{gender,hire},new Dictionary<Guid,Table>{{root.GUID,root},{lookup.GUID,lookup}},fields);
        var dto=SemanticLabels.Output(new(Guid.NewGuid(),"گزارش","revision",fields,Array.Empty<OutputColumnDefinition>(),0),nodes);
        Assert.Equal("جنسیت",nodes.Single(n=>n.Guid==gender.GUID).Title);Assert.Equal("نوع استخدام",nodes.Single(n=>n.Guid==hire.GUID).Title);
        Assert.Equal("پرسنل",nodes[0].SourceTitle);
        Assert.Equal("ثابت",nodes.Single(n=>n.Guid==gender.GUID).SourceTitle);
        Assert.Equal("ثابت",nodes.Single(n=>n.Guid==hire.GUID).SourceTitle);
        var restricted=SemanticLabels.Graph(root,new[]{gender,hire},new Dictionary<Guid,Table>{{root.GUID,root},{lookup.GUID,lookup}},fields.Where(f=>f.ReportTableGuid!=hire.GUID).ToArray());
        Assert.Equal("منبع میانی",restricted.Single(n=>n.Guid==hire.GUID).SourceTitle);
        Assert.Equal("فیلد 4",dto.Fields[3].Name);Assert.Equal("number",dto.Fields[3].FieldType);
        var json=JsonSerializer.Serialize(dto,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        foreach(var forbidden in new[]{"RFD_Personel","tblERPSabet","GenderID","HireID","Sabet_1","technical alias","enName","sourceAlias"})Assert.DoesNotContain(forbidden,json);
    }
}
