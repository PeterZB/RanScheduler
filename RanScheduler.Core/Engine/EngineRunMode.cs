namespace RanScheduler.Core.Engine
{
    /// <summary>
    /// 引擎运行模式，与配置的 <c>mode</c> 字段一一对应。
    /// </summary>
    public enum EngineRunMode
    {
        /// <summary>0：内存模式，不连数据库，只跑本地注册的 Memory 任务。</summary>
        Memory = 0,

        /// <summary>1：单机数据库模式，本机既是调度方也是执行方。</summary>
        SingleDb = 1,

        /// <summary>2：分布式模式，集群选主后由 Leader 调度、Worker 执行。</summary>
        Distributed = 2,
    }
}
