using RanScheduler.Core.Config;
using RanScheduler.Core.Engine;

namespace RanScheduler.Core.Hosting;

/// <summary>
/// Web 宿主集成时的引擎选项。默认是内存模式，不需要数据库。
/// </summary>
public sealed class RanSchedulerOptions
{
    /// <summary>
    /// 引擎配置；直接改这里可以设置模式、数据库连接和集群参数。
    /// </summary>
    public AppConfig Config { get; set; } = new();

    /// <summary>
    /// 可选 YAML 配置路径。设置后会替换 <see cref="Config"/> 中的内容。
    /// </summary>
    public string? ConfigPath { get; set; }

    /// <summary>
    /// 是否随宿主自动启动。设为 false 时由业务代码调用 <see cref="IRanScheduler.StartAsync"/>。
    /// </summary>
    public bool AutoStart { get; set; } = true;

    /// <summary>
    /// 是否在启动时自动建表/执行数据库迁移；默认开启。
    /// </summary>
    public bool AutoInitializeDatabase { get; set; } = true;

    /// <summary>
    /// 可选的节点显示名，用于 CLI/Admin 状态展示。
    /// </summary>
    public string? NodeName { get; set; }

    /// <summary>
    /// 是否启动 Admin gRPC 服务（默认节点端口 + 1000）。Web 宿主默认关闭，避免额外监听一个
    /// 没有认证的端口；需要通过 rs 远程管理时设为 true。
    /// </summary>
    public bool EnableAdminService { get; set; } = false;

    /// <summary>
    /// 运行模式的便捷访问器，等价于修改 <see cref="AppConfig.Mode"/>。
    /// </summary>
    public EngineRunMode Mode
    {
        get => (EngineRunMode)Config.Mode;
        set => Config.Mode = (int)value;
    }

    /// <summary>
    /// 数据库类型的便捷访问器，例如 MySql / Sqlite。
    /// </summary>
    public string DatabaseType
    {
        get => Config.Db.Type;
        set => Config.Db.Type = value;
    }

    /// <summary>
    /// 数据库连接串的便捷访问器。
    /// </summary>
    public string ConnectionString
    {
        get => Config.Db.ConnStr;
        set => Config.Db.ConnStr = value;
    }
}
