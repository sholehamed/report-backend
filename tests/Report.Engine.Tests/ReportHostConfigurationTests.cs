using System.Data;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Report.Engine.Tests;

public sealed class ReportHostConfigurationTests
{
    private const string Issuer="release-test";
    private const string Audience="release-client";
    private static readonly string SigningKey=new('k',32);
    // Connection is parsed only; no database or real credential is used.
    private const string Connection="Server=release-fixture;Database=metadata;Integrated Security=true;Encrypt=true;";

    private static Dictionary<string,string?> Settings()=>new()
    {
        ["ValidIssuer"]=Issuer,["ValidAudience"]=Audience,["IssuerSigningKey"]=SigningKey,
        ["ConnectionStrings:ReportSqlServer"]=Connection
    };

    [Fact]
    public void ActualHostRegistrationUsesConfiguredSqlConnectionAndStrictJwtParameters()
    {
        var host=Host.CreateApplicationBuilder(new HostApplicationBuilderSettings{DisableDefaults=true});
        host.Configuration.AddInMemoryCollection(Settings());
        host.AddInfrastructureServices();
        using var services=host.Services.BuildServiceProvider();
        using var db=services.GetRequiredService<IDbConnection>();
        var sql=new SqlConnectionStringBuilder(Assert.IsType<SqlConnection>(db).ConnectionString);
        Assert.Equal("release-fixture",sql.DataSource);
        Assert.Equal("metadata",sql.InitialCatalog);
        Assert.True(sql.IntegratedSecurity);

        var jwt=services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters;
        Assert.True(jwt.ValidateIssuer);
        Assert.True(jwt.ValidateAudience);
        Assert.True(jwt.ValidateIssuerSigningKey);
        Assert.True(jwt.ValidateLifetime);
        Assert.True(jwt.RequireExpirationTime);
        Assert.True(jwt.RequireSignedTokens);
        var handler=new JwtSecurityTokenHandler();
        var now=DateTime.UtcNow;
        string Token(DateTime? expires,string issuer=Issuer,string audience=Audience,string? key=null)
            =>handler.WriteToken(new JwtSecurityToken(issuer,audience,
                new[]{new Claim("Id",Guid.NewGuid().ToString())},
                now.AddMinutes(-30),expires,
                new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key??SigningKey)),SecurityAlgorithms.HmacSha256)));
        Assert.True(handler.ValidateToken(Token(now.AddMinutes(30)),jwt,out _).Identity?.IsAuthenticated==true);
        Assert.Throws<SecurityTokenExpiredException>(()=>handler.ValidateToken(Token(now.AddMinutes(-15)),jwt,out _));
        Assert.ThrowsAny<SecurityTokenException>(()=>handler.ValidateToken(Token(null),jwt,out _));
        Assert.ThrowsAny<SecurityTokenException>(()=>handler.ValidateToken(Token(now.AddMinutes(30),issuer:"other"),jwt,out _));
        Assert.ThrowsAny<SecurityTokenException>(()=>handler.ValidateToken(Token(now.AddMinutes(30),audience:"other"),jwt,out _));
        Assert.ThrowsAny<SecurityTokenException>(()=>handler.ValidateToken(Token(now.AddMinutes(30),key:new string('x',32)),jwt,out _));
    }

    [Fact]
    public void MissingHostConfigurationFailsWithSettingNameAndNoFallback()
    {
        var config=new ConfigurationBuilder().AddInMemoryCollection().Build();
        Assert.Contains("ConnectionStrings:ReportSqlServer",Assert.Throws<InvalidOperationException>(
            ()=>ReportHostConfiguration.RequireSqlServerConnectionString(config)).Message);
        config["ConnectionStrings:ReportSqlServer"]="   ";
        Assert.Throws<InvalidOperationException>(()=>ReportHostConfiguration.RequireSqlServerConnectionString(config));
        config["ConnectionStrings:ReportSqlServer"]=Connection;
        Assert.Equal(Connection,ReportHostConfiguration.RequireSqlServerConnectionString(config));

        foreach(var name in new[]{"ValidIssuer","ValidAudience","IssuerSigningKey"})
        {
            var settings=Settings();settings.Remove(name);
            var missing=new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            Assert.Contains(name,Assert.Throws<InvalidOperationException>(
                ()=>ReportHostConfiguration.JwtValidation(missing)).Message);
        }
    }
}
