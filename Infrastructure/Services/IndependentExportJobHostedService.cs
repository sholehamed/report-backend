using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Services;

// A host runs one sequential worker and one independent maintenance loop.
// The database claim/capacity policy remains the cross-host concurrency fence.
public sealed class IndependentExportJobHostedService(IServiceScopeFactory scopes,
    IConfiguration configuration,TimeProvider clock,ILogger<IndependentExportJobHostedService> logger):BackgroundService
{
    private bool Enabled(string name)
        =>configuration.GetValue<bool>("ReportExport:Jobs:Enabled")&&
          configuration.GetValue<bool>("ReportExport:Jobs:Storage:Enabled")&&
          configuration.GetValue<bool>("ReportExport:Jobs:"+name+":Enabled");

    private int Seconds(string key,int fallback,int min,int max)
    {
        var value=configuration.GetValue("ReportExport:Jobs:"+key,fallback);
        if(value<min||value>max)throw new InvalidOperationException("Invalid export runtime interval.");
        return value;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        =>Task.WhenAll(Work(stoppingToken),Maintain(stoppingToken));

    private async Task Work(CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            var delay=5;
            try
            {
                if(Enabled("Worker")&&configuration.GetValue<bool>("ReportExport:Jobs:Renderer:Enabled"))
                {
                    delay=Seconds("Worker:PollSeconds",2,1,300);
                    await using var scope=scopes.CreateAsyncScope();
                    var worker=scope.ServiceProvider.GetRequiredService<IndependentExportWorker>();
                    var result=await worker.RunOne(ct);
                    if(result is IndependentExportWorkerResult.HeartbeatUnavailable)
                        logger.LogWarning("Export worker heartbeat unavailable; lease recovery will determine durable state.");
                }
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
            catch(Exception)
            {
                // Do not leak credentials, frozen inputs, SQL text or paths.
                delay=10;
                logger.LogWarning("Export worker pass failed; retry with a fresh scope.");
            }
            try{await Task.Delay(TimeSpan.FromSeconds(delay),clock,ct);}
            catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
        }
    }

    private async Task Maintain(CancellationToken ct)
    {
        IndependentExportMaintenanceCursor? cursor=null;
        while(!ct.IsCancellationRequested)
        {
            var delay=5;
            try
            {
                if(Enabled("Maintenance"))
                {
                    delay=Seconds("Maintenance:PollSeconds",60,1,3600);
                    var attempts=configuration.GetValue("ReportExport:Jobs:MaxAttempts",3);
                    await using var scope=scopes.CreateAsyncScope();
                    var maintenance=scope.ServiceProvider.GetRequiredService<IndependentExportMaintenance>();
                    var page=await maintenance.RunPage(cursor,attempts,ct);
                    cursor=page.Next;
                    if(page.Errors>0)
                        logger.LogWarning("Export maintenance deferred {Count} failed cleanup operations.",page.Errors);
                }
                else cursor=null;
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
            catch(Exception)
            {
                delay=10;
                cursor=null;
                logger.LogWarning("Export maintenance pass failed; retry from a fresh scope.");
            }
            try{await Task.Delay(TimeSpan.FromSeconds(delay),clock,ct);}
            catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
        }
    }
}
