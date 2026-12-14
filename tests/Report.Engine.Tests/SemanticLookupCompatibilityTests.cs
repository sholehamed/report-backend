using Application.Core.Report_core.Queries;
using System.Text.Json;
using Xunit;

namespace Report.Engine.Tests;

public class SemanticLookupCompatibilityTests
{
    [Theory]
    [InlineData(56,4,10,0,"integer",false)]
    [InlineData(36,16,0,0,"identifier",false)]
    [InlineData(40,3,10,0,"date",false)]
    [InlineData(104,1,1,0,"boolean",false)]
    [InlineData(106,13,28,8,"decimal",false)]
    [InlineData(106,17,29,8,"",false)]
    [InlineData(108,13,28,9,"",false)]
    [InlineData(62,8,53,0,"",false)]
    [InlineData(42,8,27,7,"datetime",false)]
    [InlineData(61,8,23,3,"",false)]
    [InlineData(43,10,34,7,"",false)]
    [InlineData(167,256,0,0,"text",true)]
    [InlineData(231,512,0,0,"text",true)]
    [InlineData(231,514,0,0,"",false)]
    [InlineData(231,-1,0,0,"",false)]
    [InlineData(239,160,0,0,"",true)]
    [InlineData(175,256,0,0,"",true)]
    public void ExposesOnlyEngineCompatibleTypes(int sqlType,short bytes,byte precision,byte scale,string expected,bool display)
    {
        var c=new SourceColumn{SystemTypeId=sqlType,MaxLength=bytes,Precision=precision,Scale=scale,LookupUnsupported=false};
        var result=SemanticLookupCompatibility.Describe(c,true);
        Assert.Equal(expected.Length==0?Array.Empty<string>():new[]{expected},result.Types);
        Assert.Equal(display,result.DisplayAllowed);
    }

    [Fact]
    public void MissingMetadataUnsupportedColumnsAndMissingScopeDoNotBecomeCandidates()
    {
        var c=new SourceColumn{SystemTypeId=231,MaxLength=160,Precision=0,Scale=0,LookupUnsupported=false};
        Assert.Empty(SemanticLookupCompatibility.Describe(c,false).Types);
        Assert.False(SemanticLookupCompatibility.Describe(c,false).DisplayAllowed);
        c.LookupUnsupported=true;
        Assert.Empty(SemanticLookupCompatibility.Describe(c,true).Types);
        Assert.False(SemanticLookupCompatibility.Describe(c,true).DisplayAllowed);
        c.LookupUnsupported=false;c.MaxLength=null;
        Assert.Empty(SemanticLookupCompatibility.Describe(c,true).Types);
        Assert.False(SemanticLookupCompatibility.Describe(null,true).DisplayAllowed);
    }

    [Fact]
    public void NewFieldsAreAdditiveAndDoNotExposePhysicalDetails()
    {
        var column=new SourceColumn{SystemTypeId=231,ColumnName="PrivateColumn",MaxLength=160,Precision=0,Scale=0,LookupUnsupported=false};
        var hint=SemanticLookupCompatibility.Describe(column,true);
        var field=new SemanticSourceField(Guid.NewGuid(),"عنوان","text",true,true,hint.Types,hint.DisplayAllowed);
        var json=JsonSerializer.Serialize(field,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"lookupTypes\":[\"text\"]",json);
        Assert.Contains("\"lookupDisplayAllowed\":true",json);
        foreach(var forbidden in new[]{"PrivateColumn","systemTypeId","maxLength","precision","scale","lookupUnsupported"})
            Assert.DoesNotContain(forbidden,json);
    }
}
