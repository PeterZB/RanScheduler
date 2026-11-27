using RanScheduler.Core.Job;

namespace RanScheduler.Job
{
    public interface IJob
    {
        long JobId { get; set; }
        string JobName { get; set; }
        RunType JobRunType { get; set; }
        string JobCron { get; set; }
        int JobRetry { get; set; }
        string NextReadableTriggerTime { get; set; }
        int JobTriggerStatus { get; set; }
        long LastTriggerTime { get; set; }
        long NextTriggerTime { get; set; }
        DateTime AddTime { get; set; }
        DateTime UpdateTime { get; set; }

        public string? JobGroup { get; set; }
        public JobType? JobSourceType { get; set; } // mqtt http dll python script memory
        public string? JobData { get; set; }
        public int JobStatus { get; set; } 
        public string JobAddress { get; set; } 
        public string JobFuncName { get; set; } 

        public Func<IJobExecuteContext, JobExecuteResult> Func { get; set; }
        IJobExecuteContext Context { get; }
        JobExecuteResult Execute();
    }
}
