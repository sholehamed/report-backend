using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace Infrastructure;

// Host configuration is intentionally explicit. Do not recover with a
// hardcoded local server/account or accept an expired Identity token.
public static class ReportHostConfiguration
{
    public static string RequireSqlServerConnectionString(IConfiguration configuration)
    {
        var connectionString=configuration.GetConnectionString("ReportSqlServer");
        if(string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("ConnectionStrings:ReportSqlServer must be configured for SQL Server report access.");
        return connectionString;
    }

    public static TokenValidationParameters JwtValidation(IConfiguration configuration)
    {
        string Required(string name)
        {
            var value=configuration[name];
            if(string.IsNullOrWhiteSpace(value))
                throw new InvalidOperationException(name+" must be configured for Identity token validation.");
            return value;
        }

        return new TokenValidationParameters
        {
            ValidIssuer=Required("ValidIssuer"),
            ValidAudience=Required("ValidAudience"),
            IssuerSigningKey=new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Required("IssuerSigningKey"))),
            ValidateIssuer=true,
            ValidateAudience=true,
            ValidateIssuerSigningKey=true,
            ValidateLifetime=true,
            RequireExpirationTime=true,
            RequireSignedTokens=true
        };
    }
}
