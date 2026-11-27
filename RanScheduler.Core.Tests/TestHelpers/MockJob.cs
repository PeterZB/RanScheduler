using RanScheduler.Core.Job;
using RanScheduler.Job;
using System;

namespace RanScheduler.Core.Tests.TestHelpers
{
    /// <summary>
    /// IJob 的测试实现
    /// </summary>
    public class MockJob : IJob
    {
        public long JobId { get; set; }
        public string JobName { get; set; } = string.Empty;
        public RunType JobRunType { get; set; } = RunType.Cron;
        public string JobCron { get; set; } = "* * * * * ?";
        public int JobRetry { get; set; } = 0;
        public string NextReadableTriggerTime { get; set; } = string.Empty;
        public int JobTriggerStatus { get; set; } = 0;
        public long LastTriggerTime { get; set; } = 0;
        public long NextTriggerTime { get; set; } = 0;
        public DateTime AddTime { get; set; } = DateTime.Now;
        public DateTime UpdateTime { get; set; } = DateTime.Now;
        public string? JobGroup { get; set; } = string.Empty;
        public JobType? JobSourceType { get; set; } = JobType.Memory;
        public string? JobData { get; set; } = string.Empty;
        public int JobStatus { get; set; } = 0;
        public string JobAddress { get; set; } = string.Empty;
        public string JobFuncName { get; set; } = string.Empty;
        public Func<IJobExecuteContext, JobExecuteResult> Func { get; set; }
        public IJobExecuteContext Context { get; } = new BaseJobExecuteContext(0, "", 0, "");

        public JobExecuteResult Execute()
        {
            return Func?.Invoke(Context) ?? new JobExecuteResult { IsSuccess = false };
        }
    }
}
