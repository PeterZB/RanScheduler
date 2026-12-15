using RanScheduler.Core.Hosting;
using RanScheduler.Job;

var builder = WebApplication.CreateBuilder(args);

// 默认内存模式；任务代码只存在于当前进程。
// 需要持久化数据库时：
//   builder.Services.AddRanScheduler(options =>
//   {
//       options.Mode = EngineRunMode.SingleDb;
//       options.DatabaseType = "MySql";
//       options.ConnectionString = builder.Configuration.GetConnectionString("RanScheduler")!;
//   });
builder.Services.AddRanScheduler();

var app = builder.Build();

app.MapGet("/", () => Results.Ok(new
{
    engine = "RanScheduler",
    note = "POST /jobs to add an in-process job",
}));

app.MapPost("/jobs", async (IRanScheduler scheduler, JobRequest request) =>
{
    var jobId = await scheduler.AddJobAsync(
        request.Name,
        request.Cron,
        context =>
        {
            Console.WriteLine($"[webapi] {context.JobName} fired, job={context.JobId}");
            return new JobExecuteResult
            {
                IsSuccess = true,
                ExecuteLog = $"executed by web host at {DateTime.Now:O}",
            };
        },
        job =>
        {
            job.JobRetry = 1;
            job.JobTimeoutSeconds = 30;
        });

    return Results.Ok(new { jobId, request.Name, request.Cron });
});

app.MapDelete("/jobs/{jobId:long}", async (long jobId, IRanScheduler scheduler) =>
{
    await scheduler.RemoveJobAsync(jobId);
    return Results.NoContent();
});

app.Run();

public sealed record JobRequest(string Name, string Cron);
