using RanScheduler.Core.Log;
using RanScheduler.Core.RanTask;
using RanScheduler.Core.RanTask.Plugin;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.PlugIn
{
    /// <summary>
    /// 插件管理器
    /// </summary>
    public class PluginManager
    {
        private readonly List<ISupervisionPlugin> _supervision_plugins;
        private static readonly List<ILogProvider> _log_providers = new List<ILogProvider>();
        public PluginManager()
        {
            _supervision_plugins = new List<ISupervisionPlugin>();
        }
        public static List<ILogProvider> GetLogProviders()
        {
            return _log_providers;
        }
        public static void RegisterLogProvider(ILogProvider logPlugin)
        {
            if (logPlugin == null)
            {
                Console.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] failed to load log provider: null");
                return;
            }

            // 防止重复注册相同类型的 Provider
            var providerType = logPlugin.GetType();
            if (_log_providers.Any(p => p.GetType() == providerType))
            {
                Console.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] log provider {logPlugin.ProviderName} already registered, skipping");
                return;
            }

            _log_providers.Add(logPlugin);
            Console.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] loaded log provider: {logPlugin.ProviderName}");
        }
        public void RegisterPlugin(ISupervisionPlugin plugin)
        {
            _supervision_plugins.Add(plugin);
        }

        public async Task NotifyTaskStartingAsync(SupervisedTaskBase task)
        {
            foreach (var plugin in _supervision_plugins)
            {
                try
                {
                    await plugin.OnTaskStartingAsync(task);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ERROR] Error in plugin {plugin.GetType().Name}: {ex.Message}");
                }
            }
        }
        public async Task NotifyTaskStarting(SupervisedTaskBase task)
        {
            foreach (var plugin in _supervision_plugins)
            {
                try
                {
                    await plugin.OnTaskStartingAsync(task);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ERROR] Error in plugin {plugin.GetType().Name}: {ex.Message}");
                }
            }
        }
        public async Task NotifyTaskCompletedAsync(SupervisedTaskBase task)
        {
            foreach (var plugin in _supervision_plugins)
            {
                try
                {
                    await plugin.OnTaskCompletedAsync(task);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ERROR] Error in plugin {plugin.GetType().Name}: {ex.Message}");
                }
            }
        }

        public async Task NotifyTaskFaultedAsync(SupervisedTaskBase task, Exception exception)
        {
            foreach (var plugin in _supervision_plugins)
            {
                try
                {
                    await plugin.OnTaskFaultedAsync(task, exception);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ERROR] Error in plugin {plugin.GetType().Name}: {ex.Message}");
                }
            }
        }

        public async Task NotifyTaskCancelledAsync(SupervisedTaskBase task)
        {
            foreach (var plugin in _supervision_plugins)
            {
                try
                {
                    await plugin.OnTaskCancelledAsync(task);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ERROR] Error in plugin {plugin.GetType().Name}: {ex.Message}");
                }
            }
        }

        public async Task NotifyTaskTimeoutAsync(SupervisedTaskBase task)
        {
            foreach (var plugin in _supervision_plugins)
            {
                try
                {
                    await plugin.OnTaskTimeoutAsync(task);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ERROR] Error in plugin {plugin.GetType().Name}: {ex.Message}");
                }
            }
        }
    }
}
