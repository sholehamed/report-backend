using System.Text;
using System.Globalization;
using Application.Common.Exceptions;
using Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Report.Engine.Tests;

public sealed class IndependentExportRowSpoolTests
{
    private static IConfigurationRoot Config(string root,long max=20_000_000,bool enabled=true)
        =>new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ReportExport:Jobs:Spool:Enabled"]=enabled.ToString(),
            ["ReportExport:Jobs:Spool:Root"]=root,
            ["ReportExport:Jobs:Spool:MaxDatasetBytes"]=max.ToString(CultureInfo.InvariantCulture)
        }).Build();

    [Fact]
    public async Task CaptureAndReplayOneHundredThousandRowsWithExactNullAndUnicodeSemantics()
    {
        var root=Directory.CreateTempSubdirectory("report-rows-").FullName;
        try
        {
            var storage=new IndependentExportRowSpoolStorage(Config(root));
            const int count=100_000;
            await using(var spool=await storage.Capture(4,async(sink,ct)=>{
                for(var i=1;i<=count;i++)
                    await sink(new string?[]{i.ToString(CultureInfo.InvariantCulture),i%2==0?null:"",
                        "سلام، ۱۲۳ 😀\r\n",i%3==0?"12.34":"0"},ct);
                return count;
            }))
            {
                Assert.Equal(count,spool.Rows);Assert.Equal(4,spool.Columns);
                Assert.InRange(spool.Bytes,1,20_000_000);
                for(var pass=0;pass<2;pass++)
                {
                    long next=1;
                    decimal sum=0;
                    var actual=await spool.Replay((row,ct)=>{
                        Assert.Equal(next.ToString(CultureInfo.InvariantCulture),row[0]);
                        Assert.Equal(next%2==0?null:"",row[1]);
                        Assert.Equal("سلام، ۱۲۳ 😀\r\n",row[2]);
                        sum+=decimal.Parse(row[3]!,CultureInfo.InvariantCulture);
                        next++;
                        return ValueTask.CompletedTask;
                    });
                    Assert.Equal(count,actual);
                    Assert.Equal(count+1L,next);
                    Assert.Equal(33_333*12.34m,sum);
                }
                using(var cancelled=new CancellationTokenSource())
                {
                    int read=0;
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>spool.Replay((row,ct)=>{
                        if(++read==3)cancelled.Cancel();
                        return ValueTask.CompletedTask;
                    },cancelled.Token));
                    Assert.Equal(3,read);
                }
                Assert.Equal(count,await spool.Replay((row,ct)=>ValueTask.CompletedTask));
            }
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task FailedOrUnvalidatedCaptureNeverReturnsAHandleOrLeavesAFile()
    {
        var root=Directory.CreateTempSubdirectory("report-rows-failure-").FullName;
        try
        {
            var config=Config(root,64);
            var storage=new IndependentExportRowSpoolStorage(config);
            await Assert.ThrowsAsync<ServiceExeption>(()=>new IndependentExportRowSpoolStorage(Config(root,enabled:false))
                .Capture(1,(sink,ct)=>Task.FromResult(0L)));
            await Assert.ThrowsAsync<ServiceExeption>(()=>storage.Capture(0,(sink,ct)=>Task.FromResult(0L)));
            await Assert.ThrowsAsync<ServiceExeption>(()=>storage.Capture(1,async(sink,ct)=>{
                await sink(new[]{"x"},ct);return 2;
            }));
            await Assert.ThrowsAsync<ServiceExeption>(()=>storage.Capture(2,async(sink,ct)=>{
                await sink(new[]{"x"},ct);return 1;
            }));
            await Assert.ThrowsAsync<ServiceExeption>(()=>storage.Capture(1,async(sink,ct)=>{
                await sink(new[]{new string('x',65)},ct);return 1;
            }));
            await Assert.ThrowsAsync<ServiceExeption>(()=>storage.Capture(1,async(sink,ct)=>{
                await sink(new[]{new string('x',8001)},ct);return 1;
            }));
            await Assert.ThrowsAsync<EncoderFallbackException>(()=>storage.Capture(1,async(sink,ct)=>{
                await sink(new[]{"\uD800"},ct);return 1;
            }));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>storage.Capture(1,async(sink,ct)=>{
                await sink(new[]{"private"},ct);
                throw new InvalidOperationException("fixture post-read validation failed");
            }));
            await Assert.ThrowsAsync<ServiceExeption>(()=>storage.Capture(1,async(sink,ct)=>{
                await sink(new[]{"private"},ct);
                config["ReportExport:Jobs:Spool:Enabled"]="false";
                return 1;
            }));
            config["ReportExport:Jobs:Spool:Enabled"]="true";
            using(var cancel=new CancellationTokenSource())
                await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>storage.Capture(1,async(sink,ct)=>{
                    await sink(new[]{"private"},ct);cancel.Cancel();return 1;
                },cancel.Token));
            Assert.Empty(Directory.GetFileSystemEntries(root));
            await using(var empty=await storage.Capture(2,(sink,ct)=>Task.FromResult(0L)))
            {
                Assert.Equal(0,empty.Rows);Assert.Equal(0,empty.Bytes);
                Assert.Equal(0,await empty.Replay((row,ct)=>throw new InvalidOperationException()));
            }
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally{Directory.Delete(root,true);}
    }
}
