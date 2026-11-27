using RanScheduler.Core.Util;
using RanScheduler.Job;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Serialization;

namespace RanScheduler.Core.Job
{
    [SugarTable("RanTimeJob")]
    public class TimeJob : IJob
    {
        public TimeJob()
        {
           
        }
        public TimeJob(long jobId, string jobName,string jobCron, Func<IJobExecuteContext, JobExecuteResult> jobFunc = null, int jobRetry = 0)
        {
            JobId = jobId;
            JobName = jobName;
            JobCron = jobCron;
            JobRetry = jobRetry;
            JobRunType = RunType.Cron;
            JobSourceType = JobType.Memory;
            this.Func = jobFunc;
            this.RefreshNext(DateTimeOffset.UtcNow);
        }
        
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public int keyId { get; set; }
        public long JobId { get; set; }
        public string JobName { get; set; }
        //once interval date
        public RunType JobRunType { get; set; }
        public string JobCron { get; set; }
        public int JobRetry { get; set; } = 0;

        /// <summary>单次执行超时（秒）；0 表示使用引擎全局 job.time_out。</summary>
        public int JobTimeoutSeconds { get; set; } = 0;

        /// <summary>错过窗口策略：0 = 跳过（默认），1 = 立即补跑一次。</summary>
        public int JobMisfirePolicy { get; set; } = 0;

        /// <summary>并发策略：0 = 允许重叠，1 = 禁止重叠（上一次未结束则跳过本次）。</summary>
        public int JobConcurrencyPolicy { get; set; } = 0;
        public string NextReadableTriggerTime { get; set; }
        public int JobTriggerStatus { get; set; }
        public long LastTriggerTime { get; set; }
        public long NextTriggerTime { get; set; }

        public DateTime AddTime { get; set; }
        public DateTime UpdateTime { get; set; }

        public string? JobGroup { get; set; } = string.Empty;
        public JobType? JobSourceType { get; set; } = (int)JobType.Memory; // mqtt http dll python script memory
        public string? JobData { get; set; } = string.Empty; // JSON格式的扩展配置
        public int JobStatus { get; set; } = 0;  // 0 : 正常, 1: 暂停, 2: 弃用, 3: 只运行一次(执行后变为弃用) 
        public string JobAddress { get; set; } = string.Empty; // dll address url or script path
        public string JobFuncName { get; set; } = string.Empty; // function name in script or dll
        /// <summary>
        /// 钉选的程序集版本（内容哈希，SHA256 小写十六进制）；NULL 表示跟随存储里的当前版本。
        /// </summary>
        /// <remarks>
        /// 存储按内容寻址（<c>{assemblyName}/{hash}.dll</c>），因此哈希就是一个确定的版本：
        /// 钉住它之后，往存储里传新版本不会改变这条任务的行为；回滚就是把它改回旧哈希。
        /// 列宽 64 与哈希长度一致（IsNullable 必须显式标注，理由同 AllowedNodes）。
        /// </remarks>
        [SugarColumn(IsNullable = true, Length = 64)]
        public string? JobAssemblyHash { get; set; }
        
        // 分布式调度相关字段
        public int JobVersion { get; set; } = 1; // 版本号，用于同步检测
        // 允许执行的节点，NULL表示任意节点，逗号分隔如"node-01,node-02"
        // IsNullable 必须显式标注：SqlSugar 对引用类型默认生成 NOT NULL，与"NULL=任意节点"的约定相反，
        // 会让 AddJob 在新建的表上直接违反非空约束
        [SugarColumn(IsNullable = true)]
        public string? AllowedNodes { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow; // 最后更新时间，用于变更检测

        [SugarColumn(IsIgnore = true)]
        public Func<IJobExecuteContext, JobExecuteResult> Func { get; set; }

        private BaseJobExecuteContext? _context;

        /// <summary>
        /// 执行上下文：沿用构造时的实例；经数据库反序列化的实例在首次访问时补建，避免 Execute() 空引用。
        /// </summary>
        [SugarColumn(IsIgnore = true)]
        public IJobExecuteContext Context => ExecutionContext;

        /// <summary>
        /// 强类型的执行上下文，供执行器写入本次执行的取消令牌。
        /// </summary>
        [SugarColumn(IsIgnore = true)]
        public BaseJobExecuteContext ExecutionContext => _context ??= new BaseJobExecuteContext(JobId, JobName, JobRetry, JobCron);

        public JobExecuteResult Execute()
        {
            return Func.Invoke(Context);
        }
    }
}
