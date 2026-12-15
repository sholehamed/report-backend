using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Web.Endpoints;
using Xunit;

namespace Report.Engine.Tests;

// Exercise real font bytes through the parser, mandatory isolated sanitizer,
// private storage and PDF renderer. Identity/HTTP authorization is tested
// separately; this does not substitute for an authenticated upload journey.
public class CustomPrintFontLifecycleTests
{
    [Fact]
    public async Task IsolatedMultipartFacesRemainPinnedAcrossVersionsAndRenderAsText()
    {
        if(Environment.GetEnvironmentVariable("REPORT_FONT_REQUIRE_LIFECYCLE")!="true")return;
        string Required(string name)
        {
            var value=Environment.GetEnvironmentVariable(name);
            Assert.False(string.IsNullOrWhiteSpace(value),name);
            return value!;
        }
        var sample=Required("REPORT_FONT_SAMPLE");
        var boldSample=Required("REPORT_FONT_BOLD_SAMPLE");
        var root=Path.Combine(Path.GetTempPath(),"font-lifecycle-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var work=Path.Combine(root,"work");
        Directory.CreateDirectory(work);
        try
        {
            var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
                ["ReportExport:Fonts:Sanitizer:Enabled"]="true",
                ["ReportExport:Fonts:Sanitizer:BundleRoot"]=Required("REPORT_FONT_OTS_BUNDLE"),
                ["ReportExport:Fonts:Sanitizer:RequireIsolationLauncher"]="true",
                ["ReportExport:Fonts:Sanitizer:IsolationLauncherPath"]=Required("REPORT_FONT_OTS_LAUNCHER"),
                ["ReportExport:Fonts:Sanitizer:WorkRoot"]=work,
                ["ReportExport:Fonts:Storage:Enabled"]="true",
                ["ReportExport:Fonts:Storage:Root"]=Path.Combine(root,"assets"),
                ["ReportExport:Pdf:Enabled"]="true",
                ["ReportExport:Pdf:ExecutablePath"]=Required("REPORT_FONT_CHROME"),
                ["ReportExport:Pdf:ChromiumSandbox"]="false"
            }).Build();
            using var services=new ServiceCollection().BuildServiceProvider();
            using var body=new MultipartFormDataContent("real-font-fixture");
            body.Add(new StringContent("فونت نمونه",Encoding.UTF8),"displayName");
            body.Add(new StringContent("DejaVu distribution license"),"licenseDeclaration");
            body.Add(new StringContent("true"),"confirmsEmbeddingRights");
            body.Add(new ByteArrayContent(await File.ReadAllBytesAsync(sample)),"regular","regular.ttf");
            body.Add(new ByteArrayContent(await File.ReadAllBytesAsync(boldSample)),"bold","bold.ttf");
            var payload=await body.ReadAsByteArrayAsync();
            using var requestBody=new MemoryStream(payload,writable:false);
            var context=new DefaultHttpContext{RequestServices=services};
            context.Request.Body=requestBody;
            context.Request.ContentLength=payload.Length;
            context.Request.ContentType=body.Headers.ContentType!.ToString();
            using var upload=await CustomPrintFontMultipart.Read(context,8_000_000,default);
            var sanitizer=new OtsPrintFontSanitizer(config);
            var regular=await sanitizer.SanitizeAsync(upload.Regular);
            var bold=await sanitizer.SanitizeAsync(upload.Bold!);
            PersianPrintFontCoverage.Require(regular);
            PersianPrintFontCoverage.Require(bold);
            Assert.NotEqual(regular.Sha256,bold.Sha256);
            Assert.Empty(Directory.GetFileSystemEntries(work));
            var org=Guid.NewGuid();var role=Guid.NewGuid();var family=Guid.NewGuid();
            var store=new PrivateCustomPrintFontStorage(config);
            var first=store.Retain(org,role,family,upload.Metadata.DisplayName,upload.Metadata.LicenseDeclaration,regular,null);
            var second=store.Retain(org,role,family,upload.Metadata.DisplayName,upload.Metadata.LicenseDeclaration,regular,bold);
            Assert.NotEqual(first.Reference.VersionId,second.Reference.VersionId);
            Assert.Equal(first.Reference.FamilyId,second.Reference.FamilyId);
            var reopened=new PrivateCustomPrintFontStorage(config);
            var catalog=reopened.List(org).Select(d=>CustomPrintFontReportPolicy.Project(org,d)).ToArray();
            Assert.Equal(2,catalog.Length);
            Assert.False(Assert.Single(catalog,x=>x.Reference==first.Reference).HasBold);
            Assert.True(Assert.Single(catalog,x=>x.Reference==second.Reference).HasBold);
            Assert.Empty(reopened.List(Guid.NewGuid()));
            Assert.Throws<ServiceExeption>(()=>reopened.Resolve(Guid.NewGuid(),first.Reference));
            await using var renderer=new ChromiumReportPdfRenderer(config);
            foreach(var reference in new[]{first.Reference,second.Reference})
            {
                var asset=reopened.Resolve(org,reference);
                var selected=IndependentPrintFont.FromCustom(asset);
                Assert.Equal(regular.Sha256,Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(selected.RegularBase64))).ToLowerInvariant());
                Assert.Equal(reference==second.Reference,selected.HasBold);
                if(selected.HasBold)Assert.Equal(bold.Sha256,Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(selected.BoldBase64))).ToLowerInvariant());
                var document=new IndependentPdfDocument("گزارش نمونه",new[]{
                    new IndependentPdfDataset("نمونه",new[]{new IndependentPdfColumn(120,"start")},1,
                        new[]{new IndependentPdfCell(0,0,1,1,"HEADER")},true,
                        new IReadOnlyList<string?>[]{new string?[]{"سلام، REPORT-FONT-123"}},null,1)})
                    {PrintSettings=IndependentPrintSettingsContract.Default with{Font=reference}};
                var pdf=await renderer.RenderWithFontAsync(document,selected);
                var path=Path.Combine(root,reference.VersionId+".pdf");
                await File.WriteAllBytesAsync(path,pdf);
                var fonts=await Run("pdffonts",path);
                Assert.Contains(fonts.Split('\n'),line=>line.Contains("DejaVuSans",StringComparison.OrdinalIgnoreCase)&&
                    line.Split(' ',StringSplitOptions.RemoveEmptyEntries).Count(s=>s=="yes")>=2);
                var text=await Run("pdftotext","-layout",path,"-");
                Assert.Contains("REPORT-FONT-123",text);
                Assert.Contains("س",text);
            }
        }
        finally{Directory.Delete(root,true);}
    }

    private static async Task<string> Run(string command,params string[] args)
    {
        using var process=new Process{StartInfo=new ProcessStartInfo{
            FileName=command,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true}};
        foreach(var arg in args)process.StartInfo.ArgumentList.Add(arg);
        Assert.True(process.Start());
        var output=process.StandardOutput.ReadToEndAsync();
        var error=process.StandardError.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try{await process.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){process.Kill(true);throw;}
        Assert.True(process.ExitCode==0,await error);
        return await output;
    }
}
