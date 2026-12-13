using System.Data;
using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class ReportParameterContractTests
{
    private static ReportParameterValue Value(params string[] values)=>new("value",values);
    private static ReportParameterDocument Document(params ReportParameterDefinition[] parameters)=>new(1,parameters);
    private static ReportParameterTarget Sql(Guid dataset,Guid revision,string name,string type="integer",bool required=true,bool system=false)
        =>new(new(dataset,"sql",revision,name),type,"single","sql",required,system);
    private static ReportParameterDefinition Parameter(ReportParameterTarget target,string control="number",string source="free",
        bool required=true,ReportParameterValue? fallback=null,IReadOnlyList<ReportParameterOption>? options=null)
        =>new(Guid.NewGuid(),"value",target.Type,target.Cardinality,required,new("عنوان",control,0),source,
            options??Array.Empty<ReportParameterOption>(),fallback,new[]{target.Binding});
    private static ReportParameterBindings Bind(ReportParameterDefinition p,ReportParameterTarget target,ReportParameterValue? value=null)
        =>ReportParameterContract.Bind(Document(p),new[]{target},
            value==null?null:new[]{new ReportParameterInput(p.Id,value)},Guid.NewGuid());

    [Fact]
    public void OneInputMapsToTwoPinnedSqlTargetsAndKeepsSystemTargetsServerBound()
    {
        var a=Sql(Guid.NewGuid(),Guid.NewGuid(),"@min");
        var b=Sql(Guid.NewGuid(),Guid.NewGuid(),"@threshold");
        var system=Sql(b.Binding.DatasetGuid,b.Binding.RevisionGuid!.Value,"@CurrentOrgLocationGUID","identifier",system:true);
        var p=Parameter(a,fallback:Value("5")) with{
            Bindings=new[]{a.Binding with{SqlParameter="@MIN"},b.Binding}};
        var targets=new[]{a,b,system};
        var defaults=ReportParameterContract.Bind(Document(p),targets,null,Guid.NewGuid());
        Assert.Equal("5",defaults.SqlValues[a.Binding.DatasetGuid]["@min"]);
        Assert.Equal("5",defaults.SqlValues[b.Binding.DatasetGuid]["@threshold"]);
        var runtime=ReportParameterContract.Bind(Document(p),targets,new[]{new ReportParameterInput(p.Id,Value("0"))},Guid.NewGuid());
        Assert.Equal("0",runtime.SqlValues[a.Binding.DatasetGuid]["@min"]);
        Assert.Equal("0",runtime.SqlValues[b.Binding.DatasetGuid]["@threshold"]);
        Assert.False(runtime.SqlValues[b.Binding.DatasetGuid].ContainsKey("@CurrentOrgLocationGUID"));
        Assert.Empty(runtime.FilterValues);
        Assert.Throws<ServiceExeption>(()=>ReportParameterContract.Bind(Document(p with{
            Bindings=new[]{a.Binding,b.Binding with{RevisionGuid=Guid.NewGuid()}}}),targets,null,Guid.NewGuid()));
        Assert.Throws<ServiceExeption>(()=>ReportParameterContract.Bind(Document(p with{
            Bindings=new[]{a.Binding}}),targets,null,Guid.NewGuid()));
        Assert.Throws<ServiceExeption>(()=>ReportParameterContract.Bind(Document(p with{
            Bindings=new[]{a.Binding,b.Binding,system.Binding}}),targets,null,Guid.NewGuid()));
    }

    [Fact]
    public void DerivesSqlTargetsFromValidatedDraftWithExactRevisionAndType()
    {
        var dataset=Guid.NewGuid();var revision=Guid.NewGuid();
        var draft=new CustomQueryDraft(1,Guid.NewGuid(),"آزمایش","SELECT Id FROM dbo.Lab WHERE Id = @id AND OrgLocationGUID = @CurrentOrgLocationGUID",
            new[]{new CustomQueryParameter("@id","شناسه","integer",true,"user"),
                  new CustomQueryParameter("@CurrentOrgLocationGUID","سازمان","identifier",true,"system")});
        var targets=ReportParameterContract.SqlTargets(dataset,revision,draft);
        Assert.Equal(2,targets.Count);
        Assert.Equal(new ReportParameterBinding(dataset,"sql",revision,"@id"),targets[0].Binding);
        Assert.Equal("integer",targets[0].Type);Assert.True(targets[0].Required);
        Assert.True(targets[1].System);
        Assert.Throws<ServiceExeption>(()=>ReportParameterContract.SqlTargets(dataset,revision,draft with{Sql="DELETE FROM dbo.Lab"}));
    }

    [Fact]
    public void ManualOptionsAndDefaultsAreTypedAndNotReplaceableWithForgedValues()
    {
        var target=Sql(Guid.NewGuid(),Guid.NewGuid(),"@year");
        var p=Parameter(target,"select","manual",fallback:Value("1405"),
            options:new[]{new ReportParameterOption("1404","سال قبل"),new ReportParameterOption("1405","سال جاری")});
        Assert.Equal("1405",Bind(p,target).SqlValues[target.Binding.DatasetGuid]["@year"]);
        Assert.Equal("1404",Bind(p,target,Value("1404")).SqlValues[target.Binding.DatasetGuid]["@year"]);
        Assert.Throws<ServiceExeption>(()=>Bind(p,target,Value("1406")));
        Assert.Throws<ServiceExeption>(()=>Bind(p,target,Value("1405","1404")));
        Assert.Throws<ServiceExeption>(()=>Bind(p with{Default=Value("1406")},target,Value("1404")));
        Assert.Throws<ServiceExeption>(()=>Bind(p with{Options=new[]{new ReportParameterOption("01","یک"),new ReportParameterOption("1","یک دیگر")}},target));
        Assert.Throws<ServiceExeption>(()=>Bind(p with{Options=new[]{new ReportParameterOption("not a number","نامعتبر")}},target));
    }

    [Fact]
    public void DistinguishesOptionalNullEmptyTextAndSkippedFilter()
    {
        var sql=Sql(Guid.NewGuid(),Guid.NewGuid(),"@title","text",false);
        var p=Parameter(sql,"text",required:false);
        Assert.Null(Bind(p,sql).SqlValues[sql.Binding.DatasetGuid]["@title"]);
        Assert.Null(Bind(p,sql,new("null",Array.Empty<string>())).SqlValues[sql.Binding.DatasetGuid]["@title"]);
        Assert.Equal("",Bind(p,sql,Value("")).SqlValues[sql.Binding.DatasetGuid]["@title"]);
        Assert.Throws<ServiceExeption>(()=>Bind(p,sql,new("skip",Array.Empty<string>())));
        Assert.Throws<ServiceExeption>(()=>Bind(p with{Required=true},sql));
        Assert.Throws<ServiceExeption>(()=>Bind(p with{Required=true},sql,new("null",Array.Empty<string>())));
        var field=Guid.NewGuid();
        var filter=new RuntimeFilter(Guid.NewGuid(),field,"عنوان","text","eq",new());
        var target=ReportParameterContract.LegacyTarget(Guid.NewGuid(),filter,new("[Title]",231));
        var legacy=Parameter(target,"text",required:false);
        Assert.Empty(Bind(legacy,target).FilterValues);
        Assert.Empty(Bind(legacy,target,new("skip",Array.Empty<string>())).FilterValues);
        Assert.Throws<ServiceExeption>(()=>Bind(legacy,target,new("null",Array.Empty<string>())));
        Assert.Equal("",Assert.Single(Assert.Single(Bind(legacy,target,Value("")).FilterValues[target.Binding.DatasetGuid]).Values));
    }

    [Fact]
    public void HiddenDefaultsAndOrganizationValuesCannotBeSuppliedByClient()
    {
        var target=Sql(Guid.NewGuid(),Guid.NewGuid(),"@org","identifier");
        var org=Guid.NewGuid();
        var p=Parameter(target,"identifier","organization") with{Presentation=new("سازمان","identifier",0,Visibility:"hidden")};
        var resolved=ReportParameterContract.Bind(Document(p),new[]{target},null,org);
        Assert.Equal(org.ToString("D"),resolved.SqlValues[target.Binding.DatasetGuid]["@org"]);
        Assert.Throws<ServiceExeption>(()=>ReportParameterContract.Bind(Document(p),new[]{target},
            new[]{new ReportParameterInput(p.Id,Value(Guid.NewGuid().ToString("D")))},org));
        Assert.Throws<ServiceExeption>(()=>ReportParameterContract.Bind(Document(p),new[]{target},null,Guid.Empty));
        Assert.Throws<ServiceExeption>(()=>Bind(p with{Presentation=new("سازمان","identifier",0)},target));
        var scalar=Sql(Guid.NewGuid(),Guid.NewGuid(),"@limit");
        var hidden=Parameter(scalar,fallback:Value("10")) with{Presentation=new("حد","number",0,Visibility:"readonly")};
        Assert.Equal("10",Bind(hidden,scalar).SqlValues[scalar.Binding.DatasetGuid]["@limit"]);
        Assert.Throws<ServiceExeption>(()=>Bind(hidden,scalar,Value("9")));
    }

    [Fact]
    public void BridgesLegacyRangeAndManualMultiToExistingFilterCompiler()
    {
        var dataset=Guid.NewGuid();var field=Guid.NewGuid();var otherField=Guid.NewGuid();
        var range=new RuntimeFilter(Guid.NewGuid(),field,"تاریخ","range","between",new());
        var multi=new RuntimeFilter(Guid.NewGuid(),otherField,"وضعیت","multi","in",new(){new("0","غیرفعال"),new("1","فعال")});
        var dateBinding=new FilterBinding("[Date]",42);var statusBinding=new FilterBinding("[Status]",56);
        var a=ReportParameterContract.LegacyTarget(dataset,range,dateBinding);
        var b=ReportParameterContract.LegacyTarget(dataset,multi,statusBinding);
        var pa=Parameter(a,"range",fallback:Value("2026-03-21","2026-04-20")) with{Key="dateRange"};
        var pb=Parameter(b,"multi","manual",options:new[]{new ReportParameterOption("0","غیرفعال"),new ReportParameterOption("1","فعال")}) with{Key="status"};
        var bound=ReportParameterContract.Bind(Document(pa,pb),new[]{a,b},new[]{new ReportParameterInput(pb.Id,Value("0","1"))},Guid.NewGuid());
        var runtime=bound.FilterValues[dataset];
        Assert.Equal(range.Guid,runtime[0].FilterGuid);Assert.Equal(new[]{"2026-03-21","2026-04-20"},runtime[0].Values.ToArray());
        Assert.Equal(multi.Guid,runtime[1].FilterGuid);
        var doc=new FilterDocument(new(Guid.NewGuid(),"group","and",null,null,null,new()),new(){range,multi});
        var fields=new Dictionary<Guid,FilterBinding>{{field,dateBinding},{otherField,statusBinding}};
        var args=new List<DapperParam>();var sql=ReportFilterSql.Compile(doc,fields,runtime,args);
        Assert.Contains("[Date] >=",sql);Assert.Contains("[Date] <",sql);Assert.Contains("[Status] IN",sql);Assert.Equal(4,args.Count);
        Assert.Throws<ServiceExeption>(()=>Bind(pa,a,Value("2026-04-20","2026-03-21")));
        Assert.Throws<ServiceExeption>(()=>Bind(pa,a,Value("9999-12-30","9999-12-31")));
        Assert.Throws<ServiceExeption>(()=>Bind(pb,b,Value("0","0")));
        Assert.Throws<ServiceExeption>(()=>Bind(pb,b,Value("2")));
        Assert.Throws<ServiceExeption>(()=>ReportParameterContract.LegacyTarget(dataset,multi with{
            LookupLabelFieldGuid=Guid.NewGuid(),Options=new()},statusBinding));
    }

    [Fact]
    public void RejectsUnknownInputsDuplicateKeysOrBindingsAndIncompatibleTargets()
    {
        var a=Sql(Guid.NewGuid(),Guid.NewGuid(),"@min");var b=Sql(Guid.NewGuid(),Guid.NewGuid(),"@other","text");
        var p=Parameter(a,fallback:Value("1"));var q=Parameter(b,"text",fallback:Value("x"));
        Assert.Throws<ServiceExeption>(()=>ReportParameterContract.Bind(Document(p),new[]{a},
            new[]{new ReportParameterInput(Guid.NewGuid(),Value("1"))},Guid.NewGuid()));
        Assert.Throws<ServiceExeption>(()=>ReportParameterContract.Bind(Document(p),new[]{a},
            new[]{new ReportParameterInput(p.Id,Value("1")),new ReportParameterInput(p.Id,Value("2"))},Guid.NewGuid()));
        Assert.Throws<ServiceExeption>(()=>ReportParameterContract.Bind(Document(p,q),new[]{a,b},null,Guid.NewGuid()));
        Assert.Throws<ServiceExeption>(()=>ReportParameterContract.Bind(Document(p,p with{Id=Guid.NewGuid(),Key="second"}),new[]{a},null,Guid.NewGuid()));
        Assert.Throws<ServiceExeption>(()=>ReportParameterContract.Bind(Document(p with{Bindings=new[]{a.Binding,b.Binding}}),new[]{a,b},null,Guid.NewGuid()));
        Assert.Throws<ServiceExeption>(()=>Bind(p with{Required=false},a,Value("1")));
        Assert.Throws<ServiceExeption>(()=>Bind(p with{Presentation=new("عنوان","text",0)},a));
        Assert.Throws<ServiceExeption>(()=>Bind(p,a,Value("1; DROP TABLE Labs")));
    }

    [Fact]
    public void PlainBinderCannotBypassTableMembershipAndOldSourcesCannotSmuggleDescriptor()
    {
        var target=Sql(Guid.NewGuid(),Guid.NewGuid(),"@id");
        var source=new ReportParameterTableSource(Guid.NewGuid(),Guid.NewGuid(),"integer");
        var table=Parameter(target,"select","table",fallback:Value("1")) with{TableSource=source};
        Assert.Throws<ServiceExeption>(()=>Bind(table,target));
        Assert.Throws<ServiceExeption>(()=>Bind(Parameter(target,fallback:Value("1")) with{TableSource=source},target));
        var manual=Parameter(target,"select","manual",fallback:Value("1"),options:new[]{new ReportParameterOption("1","یک")});
        Assert.Throws<ServiceExeption>(()=>Bind(manual with{TableSource=source},target));
        Assert.Equal("1",Bind(manual,target).SqlValues[target.Binding.DatasetGuid]["@id"]);
    }

    [Fact]
    public void PlainBinderCannotBypassQueryMembershipOrSmuggleQueryDescriptorIntoOldSources()
    {
        var target=Sql(Guid.NewGuid(),Guid.NewGuid(),"@id");
        var query=new ReportParameterQuerySource(Guid.NewGuid(),Guid.NewGuid(),1,"integer",2);
        var definition=Parameter(target,"select","query",fallback:Value("1")) with{QuerySource=query};
        Assert.Throws<ServiceExeption>(()=>Bind(definition,target));
        Assert.Throws<ServiceExeption>(()=>Bind(Parameter(target,fallback:Value("1")) with{QuerySource=query},target));
        var manual=Parameter(target,"select","manual",fallback:Value("1"),options:new[]{new ReportParameterOption("1","یک")});
        Assert.Throws<ServiceExeption>(()=>Bind(manual with{QuerySource=query},target));
        Assert.Equal("1",Bind(manual,target).SqlValues[target.Binding.DatasetGuid]["@id"]);
    }

    [Theory]
    [InlineData("integer","9223372036854775808")]
    [InlineData("integer","1.5")]
    [InlineData("decimal","1.000000001")]
    [InlineData("decimal","1.000000000000000000000000000001")]
    [InlineData("decimal","0.000000000000000000000000000001")]
    [InlineData("decimal","99999999999999999999.9999999900000000001")]
    [InlineData("decimal","100000000000000000000")]
    [InlineData("boolean","yes")]
    [InlineData("date","2026-02-30")]
    [InlineData("datetime","2026-01-01T10:00:00+03:30")]
    [InlineData("identifier","1234")]
    public void ScalarParserRejectsInvalidTransportValues(string type,string value)
        =>Assert.Throws<ServiceExeption>(()=>ReportParameterScalar.Parse(type,true,value));

    [Fact]
    public void ScalarParserPreservesSqlTypesAndNull()
    {
        Assert.Equal(((object?)0L,DbType.Int64),ReportParameterScalar.Parse("integer",true,"0"));
        Assert.Equal(((object?)12.34m,DbType.Decimal),ReportParameterScalar.Parse("decimal",true,"12.34"));
        Assert.Equal(((object?)99999999999999999999.99999999m,DbType.Decimal),ReportParameterScalar.Parse("decimal",true,"99999999999999999999.99999999"));
        Assert.Equal(((object?)0.125m,DbType.Decimal),ReportParameterScalar.Parse("decimal",true,"+000.1250000000"));
        Assert.Equal(((object?)false,DbType.Boolean),ReportParameterScalar.Parse("boolean",true,"0"));
        Assert.Equal(((object?)"",DbType.String),ReportParameterScalar.Parse("text",true,""));
        Assert.Equal(((object?)null,DbType.String),ReportParameterScalar.Parse("text",false,null));
        Assert.Throws<ServiceExeption>(()=>ReportParameterScalar.Parse("text",true,null));
    }
}
