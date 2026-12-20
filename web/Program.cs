using Web.Endpoints;
using web.Infrastructure;

using Infrastructure.Data;
using web.Extensions;

// Explicit operator diagnostic exits before reading web configuration,
// registering services, starting listeners, or initializing the database.
if(args.Length>0&&args[0]==Web.Infrastructure.PdfRuntimePreflight.Command)
{
    Environment.ExitCode=await Web.Infrastructure.PdfRuntimePreflight.Run(args,Console.Out,Console.Error);
    return;
}

var builder = WebApplication.CreateBuilder(args);
ReportFeatures.EnableAll(builder.Configuration);
var localIdentity = web.Infrastructure.LocalDevelopmentIdentityHost.Configure(builder.Configuration,builder.Environment,
    Environment.GetEnvironmentVariable("Report_URL"),Environment.GetEnvironmentVariable("Report_GRPCUrl"));
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowSpecificOrigins", builder =>
    {
        builder.WithOrigins("http://localhost:4200")
            .AllowAnyHeader()
            .AllowAnyMethod()
            .WithExposedHeaders("Content-Disposition");
    });
});
// Add services to the container.

builder.AddApplicationServices();
builder.AddInfrastructureServices();
builder.AddWebServices();
ReportExportHost.Configure(builder,localIdentity);

builder.Services.AddAuthentication()
   ;
var app = builder.Build();
app.UseRouting();
app.UseCors("AllowSpecificOrigins");
app.UseExceptionHandler(_ => { });
if (localIdentity != null)
{
    app.UseAuthentication();
    app.Use(next => context => localIdentity.InvokeAsync(context,next));
}
// Configure the HTTP request pipeline.



await app.InitialiseDatabaseAsync();
if (app.Environment.IsDevelopment())
{
    //AutoCommiter.AutoCommit();
}


// The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
//app.UseHsts();
//app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseSwaggerUi(settings =>
{
    settings.Path = "/api";
    settings.DocumentPath = "/api/specification.json";
});




app.MapAllGrpcServices();
    app.Map("/", () => Results.Redirect("/HSE"));



app.MapEndpoints();
app.MapIndependentExportJobs();
app.MapIndependentPivotExports();
app.MapIndependentQueryExports();

app.Run();

public partial class Program
{
}