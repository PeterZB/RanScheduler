using RanScheduler.Core.Config;
using EngineRunMode = RanScheduler.Core.Engine.EngineRunMode;
using System;
using System.IO;

namespace RanScheduler.Starter.Tools
{
    public static class ConfigTool
    {
        /// <summary>
        /// 解析最终配置文件路径。优先使用用户自定义路径，否则按模式查找默认配置。
        /// </summary>
        public static string ResolveConfigPath(EngineRunMode? mode, string? customConfigPath)
        {
            if (!string.IsNullOrWhiteSpace(customConfigPath))
            {
                return Path.GetFullPath(customConfigPath);
            }

            if (!mode.HasValue)
            {
                throw new ArgumentException("未指定运行模式或配置文件路径。");
            }

            return GetConfigFileFullPath(mode.Value);
        }

        /// <summary>
        /// 获取默认配置文件完整路径。优先查找程序目录下的 config/，
        /// 找不到时向上回溯查找解决方案根目录下的 config/。
        /// </summary>
        public static string GetConfigFileFullPath(EngineRunMode mode)
        {
            string fileName = GetConfigFileName(mode);
            string? found = FindConfigFilePath(fileName);
            if (!string.IsNullOrEmpty(found))
            {
                return found;
            }

            // Fallback: 返回程序目录下的路径（可能不存在，便于后续报错提示）
            string appDirectory = AppContext.BaseDirectory;
            string configDirectory = Path.Combine(appDirectory, "config");
            if (!Directory.Exists(configDirectory))
            {
                try { Directory.CreateDirectory(configDirectory); } catch { }
            }
            return Path.Combine(configDirectory, fileName);
        }

        /// <summary>
        /// 在程序目录及父目录中查找指定配置文件。
        /// </summary>
        private static string? FindConfigFilePath(string fileName)
        {
            string current = AppContext.BaseDirectory;
            for (int i = 0; i < 10; i++)
            {
                string candidate = Path.Combine(current, "config", fileName);
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
                current = Path.GetDirectoryName(current) ?? current;
                if (string.IsNullOrEmpty(current))
                {
                    break;
                }
            }
            return null;
        }

        /// <summary>
        /// 根据模式获取对应的配置文件名
        /// </summary>
        private static string GetConfigFileName(EngineRunMode mode) => mode switch
        {
            EngineRunMode.Memory => "memory.yaml",
            EngineRunMode.SingleDb => "single.yaml",
            EngineRunMode.Distributed => "cluster.yaml",
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        /// <summary>
        /// 检测指定模式的配置文件是否存在（用于启动前校验）
        /// </summary>
        public static bool CheckConfigFile(EngineRunMode mode)
        {
            string configPath = GetConfigFileFullPath(mode);
            string configFileName = GetConfigFileName(mode);

            Console.WriteLine($"========================================");
            Console.WriteLine($"运行模式: {mode}");
            Console.WriteLine($"配置文件: {configFileName}");
            Console.WriteLine($"完整路径: {configPath}");
            Console.WriteLine($"========================================");

            if (File.Exists(configPath))
            {
                Console.WriteLine($"✅ 配置文件存在。");
                return true;
            }

            Console.WriteLine($"❌ 配置文件不存在！");
            Console.WriteLine();
            Console.WriteLine($"请确保目录结构如下（开发环境）：");
            Console.WriteLine($"  <解决方案根目录>/");
            Console.WriteLine($"  ├── RanScheduler.Starter/");
            Console.WriteLine($"  ├── config/");
            Console.WriteLine($"  │   └── {configFileName}");
            Console.WriteLine($"  └── RanScheduler.Console/");
            Console.WriteLine();
            Console.WriteLine($"实际查找路径: {Path.GetFullPath(configPath)}");

            return false;
        }
    }
}
