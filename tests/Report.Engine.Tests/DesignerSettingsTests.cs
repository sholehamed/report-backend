using Application.Core.Report_core.Queries;
using Application.Common.Exceptions;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;
namespace Report.Engine.Tests;
public class DesignerSettingsTests
{
    [Fact]
    public void SettingsAreInstanceScopedAndRejectInvalidInput()
    {
        var a=Guid.NewGuid();var b=Guid.NewGuid();
        var settings=new DesignerSettings(new(){{Guid.Empty,new(10,20)},{a,new(200,20)}},new(){{a,"left"}});
        var json=DesignerSettingsDocument.Write(settings);var restored=DesignerSettingsDocument.Read(json);
        Assert.Equal("LEFT JOIN",DesignerSettingsDocument.JoinKeyword(DesignerSettingsDocument.Mode(restored,a)));
        Assert.Equal("INNER JOIN",DesignerSettingsDocument.JoinKeyword(DesignerSettingsDocument.Mode(restored,b)));
        Assert.Equal("INNER JOIN",DesignerSettingsDocument.JoinKeyword(DesignerSettingsDocument.Mode(DesignerSettingsDocument.Read(null),a)));
        Assert.Equal(200,restored.Positions[a].X);
        Assert.Throws<ServiceExeption>(()=>DesignerSettingsDocument.JoinKeyword("anything else"));
        Assert.Throws<ServiceExeption>(()=>DesignerSettingsDocument.ValidatePositions(new(){{b,new(0,0)}},new HashSet<Guid>{a}));
        Assert.Throws<ServiceExeption>(()=>DesignerSettingsDocument.ValidatePositions(new(){{a,new(double.NaN,0)}},new HashSet<Guid>{a}));
        Assert.NotEqual(DesignerSettingsDocument.Revision(null),DesignerSettingsDocument.Revision(json));
    }
    [Fact]
    public void DimensionsRoundTripAndLegacyPositionsRemainValid()
    {
        var id=Guid.NewGuid();
        var legacy=DesignerSettingsDocument.Read("{\"positions\":{},\"joinModes\":{}}");
        Assert.Empty(legacy.Positions);
        var settings=new DesignerSettings(new(){{id,new(1,2,500,400)}},new(),Guid.NewGuid());
        var restored=DesignerSettingsDocument.Read(DesignerSettingsDocument.Write(settings));
        Assert.Equal(500d,restored.Positions[id].Width!.Value);
        Assert.Equal(400d,restored.Positions[id].Height!.Value);
        Assert.Equal(settings.GraphRevision,restored.GraphRevision);
        DesignerSettingsDocument.ValidatePositions(restored.Positions,new HashSet<Guid>{id});
        Assert.Throws<ServiceExeption>(()=>DesignerSettingsDocument.ValidatePositions(new(){{id,new(1,2,299,400)}},new HashSet<Guid>{id}));
        Assert.Throws<ServiceExeption>(()=>DesignerSettingsDocument.ValidatePositions(new(){{id,new(1,2,400,1001)}},new HashSet<Guid>{id}));
    }
    [Fact]
    public async Task OptionalRelationshipRetainsRootRowsWithoutRelaxingDestinationPredicates()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        await con.ExecuteAsync("CREATE TABLE #P(Id int,LookupId int,Org int); CREATE TABLE #L(Id int,Kind int,Org int,Deleted bit); INSERT #P VALUES(1,1,1),(2,2,1),(3,3,1),(4,1,2); INSERT #L VALUES(1,10,1,0),(1,20,1,0),(2,10,2,0),(3,10,1,1);");
        string Sql(string mode)=>"SELECT p.Id AS Person,s.Id AS Related FROM #P p "+DesignerSettingsDocument.JoinKeyword(mode)+" #L s ON p.LookupId=s.Id AND s.Kind=@kind AND s.Org=@org AND s.Deleted=0 WHERE p.Org=@org ORDER BY p.Id";
        var inner=(await con.QueryAsync<(int Person,int? Related)>(Sql("inner"),new{kind=10,org=1})).ToList();
        var left=(await con.QueryAsync<(int Person,int? Related)>(Sql("left"),new{kind=10,org=1})).ToList();
        Assert.Single(inner);Assert.Equal(3,left.Count);Assert.Equal(1,left[0].Related);Assert.Null(left[1].Related);Assert.Null(left[2].Related);
    }
}
