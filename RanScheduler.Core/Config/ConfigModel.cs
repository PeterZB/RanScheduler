using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using YamlDotNet.Serialization;

namespace RanScheduler.Core.Config
{
    public class AppConfig
    {
        [Required]
        [YamlMember(Alias = "mode")]
        public int Mode { get; set; } = 0; // 0:内存版 , 1: 单机版 2: 分布式版
        [YamlMember(Alias = "job")]
        public AppJobConfig Job { get; set; } = new AppJobConfig();
        [YamlMember(Alias = "db")]
        public AppDatabase Db { get; set; } = new AppDatabase();
        [YamlMember(Alias = "cluster")]
        public ClusterConfig? Cluster { get; set; }

        /// <summary>
        /// 本节点的显示名；由宿主填入（<c>RanScheduler.Console</c> 用配置文件名）。
        /// </summary>
        /// <remarks>
        /// 不写进 YAML：单机与内存模式没有 <c>cluster.node_id</c>，而这个名字要出现在 Admin 状态里
        /// （<c>rs status</c> 的那一列），否则运维只能看到一个 "single-node"。
        /// 分布式模式仍以 <c>cluster.node_id</c>（选举用的节点 id）为准。
        /// </remarks>
        [YamlIgnore]
        public string? NodeName { get; set; }
    }
    public class AppDatabase 
    {
        [YamlMember(Alias = "log_enabled")]
        public bool LogEnabled { get; set; } = false; // 是否启用日志数据库
        [YamlMember(Alias = "type")]
        public string Type { get; set; } = "MySql"; // mysql oracle sqlserver
        [YamlMember(Alias = "conn_str")]
        public string ConnStr { get; set; } = string.Empty;
    }
    public class AppJobConfig
    {
        [YamlMember(Alias = "max_concurrency")]
        public int MaxConcurrency { get; set; } = 20; // task 最大并发数
        [YamlMember(Alias = "time_out")]
        public int TimeOut { get; set; } = 300; // 单次执行超时时间，单位秒
        [YamlMember(Alias = "dead_lock_detection")]
        public int DeadLockDetection { get; set; } = 600; // 死锁判定阈值，单位秒；0 表示关闭死锁检测
        [YamlMember(Alias = "retry")]
        public AppJobRetryConfig Retry { get; set; } = new AppJobRetryConfig();

        /// <summary>任务最终失败时的 Webhook 地址；空表示不通知。</summary>
        [YamlMember(Alias = "failure_webhook_url")]
        public string FailureWebhookUrl { get; set; } = string.Empty;

        /// <summary>
        /// job_assignments（每次 firing 一行）的保留天数；0 表示永久保留。
        /// </summary>
        /// <remarks>
        /// 只删除终态行（Completed / Failed）——Pending / Executing 无论多旧都保留，
        /// 否则会把还在跑的认领记录当垃圾清掉。
        /// </remarks>
        [YamlMember(Alias = "assignment_retention_days")]
        public int AssignmentRetentionDays { get; set; } = 30;

        /// <summary>
        /// scheduler_logs 的保留天数；0 表示永久保留。
        /// </summary>
        [YamlMember(Alias = "log_retention_days")]
        public int LogRetentionDays { get; set; } = 30;

        /// <summary>清理循环的间隔（小时），默认 6。</summary>
        [YamlMember(Alias = "cleanup_interval_hours")]
        public int CleanupIntervalHours { get; set; } = 6;

        /// <summary>单批删除行数，默认 1000；避免一次 DELETE 锁表太久。</summary>
        [YamlMember(Alias = "cleanup_batch_size")]
        public int CleanupBatchSize { get; set; } = 1000;
    }
    public class AppJobRetryConfig 
    {
        [YamlMember(Alias = "retries")]
        public int Retries { get; set;} = 3; // 重试次数
        [YamlMember(Alias = "delay")]
        public int Delay { get; set; } = 10; // 重试间隔
        [YamlMember(Alias = "exponential_backoff")]
        public bool ExponentialBackoff { get; set;} = true; // 是否开启指数退避
    }
}
