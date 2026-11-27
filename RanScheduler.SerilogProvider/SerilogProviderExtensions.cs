using RanScheduler.Core.Log;
using RanScheduler.Core.PlugIn;

namespace RanScheduler.SerilogProvider;

/// <summary>
/// SerilogProvider 扩展方法和静态方法
/// </summary>
public static class SerilogProviderExtensions
{
    #region 扩展方法（通过实例调用）

    /// <summary>
    /// 使用默认配置注册 Serilog 日志提供程序
    /// </summary>
    public static void UseSerilog(this PluginManager pluginManager)
    {
        var provider = new SerilogProvider();
        PluginManager.RegisterLogProvider(provider);
    }

    /// <summary>
    /// 使用自定义配置注册 Serilog 日志提供程序
    /// </summary>
    public static void UseSerilog(this PluginManager pluginManager, Action<SerilogOptions> configureOptions)
    {
        var options = new SerilogOptions();
        configureOptions(options);
        var provider = new SerilogProvider(options);
        PluginManager.RegisterLogProvider(provider);
    }

    /// <summary>
    /// 使用配置选项注册 Serilog 日志提供程序
    /// </summary>
    public static void UseSerilog(this PluginManager pluginManager, SerilogOptions options)
    {
        var provider = new SerilogProvider(options);
        PluginManager.RegisterLogProvider(provider);
    }

    #endregion

    #region 静态方法（通过类名直接调用）

    /// <summary>
    /// 使用默认配置注册 Serilog 日志提供程序
    /// </summary>
    public static void UseSerilog()
    {
        var provider = new SerilogProvider();
        PluginManager.RegisterLogProvider(provider);
    }

    /// <summary>
    /// 使用自定义配置注册 Serilog 日志提供程序
    /// </summary>
    public static void UseSerilog(Action<SerilogOptions> configureOptions)
    {
        var options = new SerilogOptions();
        configureOptions(options);
        var provider = new SerilogProvider(options);
        PluginManager.RegisterLogProvider(provider);
    }

    /// <summary>
    /// 使用配置选项注册 Serilog 日志提供程序
    /// </summary>
    public static void UseSerilog(SerilogOptions options)
    {
        var provider = new SerilogProvider(options);
        PluginManager.RegisterLogProvider(provider);
    }

    #endregion
}
