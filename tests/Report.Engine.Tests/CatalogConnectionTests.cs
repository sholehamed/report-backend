using Application.Common.Exceptions;
using Application.Common.Utility.Security;
using Application.Core.Report_core.Queries;
using Application.Core.SqlDatabase_core;
using Application.Repository;
using Domain.Entities;
using Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace Report.Engine.Tests;

public sealed class CatalogConnectionTests
{
    private sealed class Env:IHostEnvironment
    {
        public string EnvironmentName{get;set;}="Development";
        public string ApplicationName{get;set;}="CatalogTest";
        public string ContentRootPath{get;set;}="";
        public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();
    }

    [Fact]
    public async Task DisabledFeatureUsesExactlyExistingConfigWithoutDatabaseOrIdentity()
    {
        var catalog=Guid.NewGuid();
        var legacy=$"Report:CustomQueryConnections:{catalog:D}:ConnectionString";
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{[legacy]="original-secret"}).Build();
        var resolver=new CatalogQueryConnectionResolver(null!,config,new Env());
        Assert.Equal("original-secret",await resolver.Resolve(catalog,"existing",default));
        var access=new CatalogConnectionAdministration(null!,resolver,config,new Env(),null!,null!,null!);
        Assert.Equal(new CatalogConnectionAccess(false,false,false),access.Access());
        Assert.DoesNotContain("private-password",new CatalogConnectionInput("localhost",1433,"reader","private-password").ToString());
    }

    [Theory]
    [InlineData(".",1433,".")]
    [InlineData("(LOCAL)",1433,"(local)")]
    [InlineData(@".\SQLEXPRESS",1433,@".\sqlexpress")]
    [InlineData(@"sql.example\REPORTS",1433,@"sql.example\reports")]
    [InlineData("localhost",1433,"tcp:localhost,1433")]
    [InlineData("sql.example",1444,"tcp:sql.example,1444")]
    public void DataSourcePreservesInstanceAddressAndExistingTcpConnections(string server,int port,string expected)
    {
        var cfg=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["Report:CatalogConnections:AllowedHosts:0"]=".",
            ["Report:CatalogConnections:AllowedHosts:1"]="sql.example"
        }).Build();
        var resolver=new CatalogQueryConnectionResolver(null!,cfg,new Env());
        var row=new CatalogQueryConnection{CatalogGuid=Guid.NewGuid(),DatabaseName="Sample",Server=server,Port=port,Username="reader"};
        var cs=new SqlConnectionStringBuilder(resolver.Build(row,"private-password"));
        Assert.Equal(expected,cs.DataSource);
        Assert.Equal("Sample",cs.InitialCatalog);
        Assert.Equal(ApplicationIntent.ReadOnly,cs.ApplicationIntent);
        Assert.False(cs.TrustServerCertificate);
    }

    [Theory]
    [InlineData(@"other.example\REPORTS",1433)]
    [InlineData(@".\instance\other",1433)]
    [InlineData(@".\",1433)]
    [InlineData(@".\instance,1444",1433)]
    [InlineData("tcp:localhost",1433)]
    [InlineData(".",1444)]
    public void InstanceSyntaxCannotBypassHostAndPortValidation(string server,int port)
    {
        var cfg=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ConnectionStrings:ReportSqlServer"]="Server=.\\SQLEXPRESS;Database=metadata;Integrated Security=true"
        }).Build();
        var resolver=new CatalogQueryConnectionResolver(null!,cfg,new Env());
        Assert.Equal(".",resolver.ValidateHost("."));
        var row=new CatalogQueryConnection{CatalogGuid=Guid.NewGuid(),DatabaseName="Sample",Server=server,Port=port,Username="reader"};
        Assert.Throws<ServiceExeption>(()=>resolver.Build(row,"private-password"));
    }

    [Fact]
    public async Task StoredCredentialIsEncryptedScopedTestedAndUsedByActualPreview()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;
        }
        var suffix=Guid.NewGuid().ToString("N");
        var database="Rpt46Catalog_"+suffix;
        var login="rpt46_reader_"+suffix;
        var password="Rpt46!aA9_"+Guid.NewGuid().ToString("N");
        var admin=new SqlConnectionStringBuilder(cs){InitialCatalog=database,Pooling=false};
        var master=new SqlConnectionStringBuilder(cs){InitialCatalog="master",Pooling=false};
        var host=admin.DataSource.StartsWith("tcp:",StringComparison.OrdinalIgnoreCase)?admin.DataSource[4..]:admin.DataSource;
        var parts=host.Split(',');
        host=parts[0];
        var port=parts.Length==2?int.Parse(parts[1]):1433;
        var user=Guid.NewGuid();var role=Guid.NewGuid();var org=Guid.NewGuid();
        var cfg=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["Report:CatalogConnections:Enabled"]="false",
            ["Report:CatalogConnections:EncryptionKey"]=Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["ConnectionStrings:ReportSqlServer"]=admin.ConnectionString,
            ["Report:LocalIdentity:Enabled"]="true",
            ["Report:EnableCustomQueryMetadata"]="true",["Report:EnableCustomQueryPreview"]="true"
        }).Build();
        var env=new Env();var context=new DefaultHttpContext();
        context.Connection.RemoteIpAddress=IPAddress.Loopback;context.Connection.LocalIpAddress=IPAddress.Loopback;
        var accessor=new HttpContextAccessor{HttpContext=context};
        var auth=new AuthService(accessor);
        var external=new ExternalService(accessor,env,cfg);
        var options=new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(admin.ConnectionString).Options;
        await using var masterConnection=new SqlConnection(master.ConnectionString);
        await masterConnection.OpenAsync();
        await using var db=new ApplicationDbContext(options,auth);
        var loginCreated=false;
        try
        {
            await db.Database.EnsureCreatedAsync();
            var catalog=new SqlDatabase{FaName="Test",EnName=database,CreatedByIP="",LastModifiedByIP=""};
            db.Add(catalog);await db.SaveChangesAsync();
            var resolver=new CatalogQueryConnectionResolver(db,cfg,env);
            var administration=new CatalogConnectionAdministration(db,resolver,cfg,env,external,auth,accessor);
            var legacy=$"Report:CustomQueryConnections:{catalog.GUID:D}:ConnectionString";
            cfg[legacy]="legacy-configuration";
            await using var source=new SqlConnection(admin.ConnectionString);await source.OpenAsync();
            await Execute(source,"DROP TABLE dbo.CatalogQueryConnection;");
            Assert.Equal("legacy-configuration",await resolver.Resolve(catalog.GUID,database,default));
            var upgrade=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-46-catalog-query-connections.sql"));
            await Execute(source,upgrade);await Execute(source,upgrade);
            cfg["Report:CatalogConnections:Enabled"]="true";
            Assert.False(administration.Access().CanManage);
            Assert.Equal("legacy-configuration",await resolver.Resolve(catalog.GUID,database,default));
            new LocalDevelopmentIdentity(user,role,org).Attach(context);
            context.User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("Id",user.ToString())},"LocalTest"));
            Assert.True(administration.Access().CanManage);
            cfg["Report:CatalogConnections:AdminRoles:0"]=Guid.NewGuid().ToString();
            Assert.False(administration.Access().CanManage);
            cfg["Report:CatalogConnections:AdminRoles:0"]=role.ToString();
            Assert.True(administration.Access().CanManage);

            await Execute(masterConnection,$"CREATE LOGIN [{login}] WITH PASSWORD='{password}', CHECK_POLICY=OFF, CHECK_EXPIRATION=OFF;");
            loginCreated=true;
            await Execute(source,$"CREATE USER [{login}] FOR LOGIN [{login}]; CREATE TABLE dbo.Lab46Rows(Id int NOT NULL,OrgLocationGUID uniqueidentifier NOT NULL,IsDeleted bit NOT NULL); GRANT SELECT ON OBJECT::dbo.Lab46Rows TO [{login}]; INSERT dbo.Lab46Rows VALUES(7,'{org:D}',0),(8,NEWID(),0),(9,'{org:D}',1);");
            var input=new CatalogConnectionInput(host,port,login,password,true);
            Assert.Equal("configuration",(await administration.Read(catalog.GUID,default)).Mode);
            await Assert.ThrowsAsync<ServiceExeption>(()=>administration.Test(catalog.GUID,input with{Server="not-an-approved-host.invalid"},default));
            Assert.True((await administration.Test(catalog.GUID,input,default)).Success);
            Assert.False(await db.CatalogQueryConnection.AnyAsync());
            if(!admin.IntegratedSecurity&&!string.IsNullOrEmpty(admin.UserID)&&!string.IsNullOrEmpty(admin.Password))
            {
                var elevated=input with{Username=admin.UserID,Password=admin.Password};
                var error=await Assert.ThrowsAsync<ServiceExeption>(()=>administration.Test(catalog.GUID,elevated,default));
                Assert.Equal(CustomQueryMetadataVerifier.ExcessiveSqlPermissions,error.Message);
                await Assert.ThrowsAsync<ServiceExeption>(()=>administration.Save(catalog.GUID,elevated,default));
                Assert.False(await db.CatalogQueryConnection.AnyAsync());
            }
            var saved=await administration.Save(catalog.GUID,input,default);
            Assert.Equal("stored",saved.Mode);
            Assert.NotNull(saved.Version);
            Assert.DoesNotContain(password,JsonSerializer.Serialize(saved));
            var stored=await db.CatalogQueryConnection.AsNoTracking().SingleAsync();
            Assert.StartsWith("v1:",stored.ProtectedPassword);
            Assert.DoesNotContain(password,stored.ProtectedPassword);
            Assert.Equal(user,stored.UpdatedBy);
            Assert.Equal(login,new SqlConnectionStringBuilder((await resolver.Resolve(catalog.GUID,database,default))!).UserID);
            await Assert.ThrowsAsync<ServiceExeption>(()=>resolver.Resolve(catalog.GUID,"other-database",default));
            await Assert.ThrowsAsync<ServiceExeption>(()=>administration.Save(catalog.GUID,input,default));
            var retained=input with{Password=null,ExpectedVersion=saved.Version};
            Assert.True((await administration.Test(catalog.GUID,retained,default)).Success);
            await Assert.ThrowsAsync<ServiceExeption>(()=>administration.Test(catalog.GUID,retained with{Username="other"},default));

            // Current report preview uses the database-backed read-only login.
            var table=new Table{SqlDatabaseGUID=catalog.GUID,EnName="Lab46Rows",Schema="dbo",Name="Sample",KeyName="Id"};
            var fields=new[]{new Field{TableGUID=table.GUID,Name="Id",EnName="Id",FieldType="int"}};
            var draft=new CustomQueryDraft(1,catalog.GUID,"Sample","SELECT Id FROM dbo.Lab46Rows",Array.Empty<CustomQueryParameter>(),new[]{new CustomQueryOutputLabel(1,"Id","شناسه")});
            var verifier=new CustomQueryMetadataVerifier(cfg,resolver);
            var preview=await verifier.Preview(draft,database,table,fields,org,new Dictionary<string,string?>(),default);
            Assert.Equal("7",Assert.Single(preview.Rows)[0]);

            // Broad database rights are still rejected by both test and execution.
            await Execute(source,$"ALTER ROLE db_datareader ADD MEMBER [{login}];");
            var broadRights=await Assert.ThrowsAsync<ServiceExeption>(()=>administration.Test(catalog.GUID,retained,default));
            Assert.Equal(CustomQueryMetadataVerifier.ExcessiveSqlPermissions,broadRights.Message);
            await Assert.ThrowsAsync<ServiceExeption>(()=>verifier.Preview(draft,database,table,fields,org,new Dictionary<string,string?>(),default));
            await Execute(source,$"ALTER ROLE db_datareader DROP MEMBER [{login}];");

            // Tampering and wrong keys fail closed; never use the legacy secret.
            cfg["Report:CatalogConnections:EncryptionKey"]=Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            await Assert.ThrowsAsync<ServiceExeption>(()=>resolver.Resolve(catalog.GUID,database,default));
            cfg["Report:CatalogConnections:Enabled"]="false";
            Assert.Equal("legacy-configuration",await resolver.Resolve(catalog.GUID,database,default));
        }
        finally
        {
            accessor.HttpContext=null;
            await db.Database.CloseConnectionAsync();
            await Execute(masterConnection,$"IF DB_ID(N'{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]; END;");
            if(loginCreated)await Execute(masterConnection,$"DROP LOGIN [{login}];");
        }
    }

    private static async Task Execute(SqlConnection db,string sql)
    {
        await using var command=new SqlCommand(sql,db){CommandTimeout=120};
        await command.ExecuteNonQueryAsync();
    }
}
