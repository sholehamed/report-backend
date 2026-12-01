namespace Application.Common.Models;

public class OcelotConfig
{
    public List<Route> Routes { get; set; } = new();
    public GlobalConfiguration GlobalConfiguration { get; set; } = new();
}

public class Route
{
    public int Priority { get; set; }
    public string DownstreamPathTemplate { get; set; }
    public string UpstreamPathTemplate { get; set; }
    public List<string> UpstreamHttpMethod { get; set; }
    public string DownstreamScheme { get; set; }
    public UpstreamHeaderTransform UpstreamHeaderTransform { get; set; } = new();
    public List<DownstreamHostAndPort> DownstreamHostAndPorts { get; set; }
    public AuthenticationOptions AuthenticationOptions { get; set; } = new();
    public RateLimitOptions RateLimitOptions { get; set; } = new();
    public bool RouteIsCaseSensitive { get; set; } = false;
    public Metadata Metadata { get; set; }
}

public class Metadata
{
    public Guid ApiId { get; set; }
}

public class RateLimitOptions
{
    public List<string> ClientWhitelist { get; set; } = new();
    public bool EnableRateLimiting { get; set; } = false;
    public int? Period { get; set; } = null;
    public double PeriodTimespan { get; set; }
    public int Limit { get; set; }
}

public class AuthenticationOptions
{
    public string? AuthenticationProviderKey { get; set; } = null;
    public List<string> AllowedScopes { get; set; } = new();
    public List<string> AuthenticationProviderKeys { get; set; } = new();
}

public class DownstreamHostAndPort
{
    public string Host { get; set; }
    public int Port { get; set; }
}

public class UpstreamHeaderTransform
{
    public string ClientIpAddresss { get; set; } = "{RemoteIpAddress}";
}

public class GlobalConfiguration
{
    public GlobalRateLimitOptions RateLimitOptions { get; set; } = new();
}

public class GlobalRateLimitOptions
{
    public string ClientIdHeader { get; set; }
    public string? QuotaExceededMessage { get; set; } = null;
    public string RateLimitCounterPrefix { get; set; } = "ocelot";
    public bool DisableRateLimitHeaders { get; set; } = false;
    public int HttpStatusCode { get; set; } = 429;
}

public class ServiceDiscoveryProvider
{
    // public string? Scheme { get; set; } = null;
    // public string? Token { get; set; } = null;
    // public string? Namespace { get; set; } = null;
    // public string Host { get; set; } = "consul";
    // public int Port { get; set; } = 8500;
    // public int PollingInterval { get; set; } = 5000;
    // public string Type { get; set; } = "Consul";
    // public string ConfigurationKey { get; set; } = "Ocelot_A";
}