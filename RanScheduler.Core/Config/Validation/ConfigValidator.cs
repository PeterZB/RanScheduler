using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.RegularExpressions;
using RanScheduler.Core.Config;
using RanScheduler.Core.Log;

namespace RanScheduler.Core.Config.Validation
{
    /// <summary>
    /// 配置验证结果
    /// </summary>
    public class ConfigValidationResult
    {
        public bool IsValid => !Errors.Any();
        public List<ConfigError> Errors { get; } = new List<ConfigError>();
        public List<ConfigWarning> Warnings { get; } = new List<ConfigWarning>();

        public void AddError(string section, string property, string message)
        {
            Errors.Add(new ConfigError { Section = section, Property = property, Message = message });
        }

        public void AddWarning(string section, string property, string message)
        {
            Warnings.Add(new ConfigWarning { Section = section, Property = property, Message = message });
        }

        public void PrintErrors()
        {
            if (!Errors.Any()) return;

            LoggerManager.LogSystem(LogLevel.Error,"[System]=====================================");
            LoggerManager.LogSystem(LogLevel.Error,"[System]  Configuration Validation Failed");
            LoggerManager.LogSystem(LogLevel.Error,"[System]=====================================");
            
            foreach (var error in Errors)
            {
                LoggerManager.LogSystem(LogLevel.Error,$"[System][{error.Section}] {error.Property}: {error.Message}");
            }
            
            LoggerManager.LogSystem(LogLevel.Error,"[System]=====================================");
            LoggerManager.LogSystem(LogLevel.Error,"[System]Please fix the configuration errors and restart.");
        }

        public void PrintWarnings()
        {
            if (!Warnings.Any()) return;

            LoggerManager.LogSystem(LogLevel.Warning,"[System]=====================================");
            LoggerManager.LogSystem(LogLevel.Warning,"[System]  Configuration Warnings");
            LoggerManager.LogSystem(LogLevel.Warning,"[System]=====================================");
            
            foreach (var warning in Warnings)
            {
                LoggerManager.LogSystem(LogLevel.Warning,$"[System][{warning.Section}] {warning.Property}: {warning.Message}");
            }
        }
    }

    public class ConfigError
    {
        public string Section { get; set; }
        public string Property { get; set; }
        public string Message { get; set; }
    }

    public class ConfigWarning
    {
        public string Section { get; set; }
        public string Property { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// 配置验证器接口
    /// </summary>
    public interface IConfigValidator
    {
        ConfigValidationResult Validate(AppConfig config);
    }

    /// <summary>
    /// 配置验证器实现
    /// </summary>
    public class ConfigValidator : IConfigValidator
    {
        public ConfigValidationResult Validate(AppConfig config)
        {
            var result = new ConfigValidationResult();

            if (config == null)
            {
                result.AddError("Root", "Config", "Configuration is null");
                return result;
            }

            // 验证基础配置
            ValidateMode(config, result);
            ValidateDatabase(config, result);
            ValidateJobConfig(config, result);

            // 如果是分布式模式，验证集群配置
            if (config.Mode == 2)
            {
                ValidateClusterConfig(config, result);
            }

            return result;
        }

        private void ValidateMode(AppConfig config, ConfigValidationResult result)
        {
            if (config.Mode < 0 || config.Mode > 2)
            {
                result.AddError("Mode", "Mode", $"Invalid mode: {config.Mode}. Valid values: 0 (Memory), 1 (SingleDb), 2 (Distributed)");
            }
        }

        private void ValidateDatabase(AppConfig config, ConfigValidationResult result)
        {
            if (config.Db == null)
            {
                result.AddError("Database", "Db", "Database configuration is missing");
                return;
            }

            // 单机数据库模式和分布式模式必须配置数据库
            if (config.Mode >= 1)
            {
                if (string.IsNullOrWhiteSpace(config.Db.ConnStr))
                {
                    result.AddError("Database", "ConnStr", "Database connection string is required for SingleDb and Distributed modes");
                }
                else
                {
                    ValidateConnectionString(config.Db.ConnStr, config.Db.Type, result);
                }
            }

            // 验证数据库类型
            var validDbTypes = new[] { "MySql", "SqlServer", "PostgreSQL", "Sqlite", "Oracle" };
            if (!validDbTypes.Contains(config.Db.Type, StringComparer.OrdinalIgnoreCase))
            {
                result.AddError("Database", "Type", $"Invalid database type: {config.Db.Type}. Valid types: {string.Join(", ", validDbTypes)}");
            }

            // SQLite 是本地文件库，文档口径是"仅适用于 SingleDb 单机部署"；
            // 多节点共享同一个文件不是受支持的拓扑，与其在运行期出现两套选主，不如在配置校验时就拒绝
            if (config.Mode == 2 && string.Equals(config.Db.Type, "Sqlite", StringComparison.OrdinalIgnoreCase))
            {
                result.AddError("Database", "Type",
                    "Sqlite is only supported in mode 1 (SingleDb): distributed mode needs a database that multiple nodes can share, such as MySql or PostgreSQL");
            }
        }

        private void ValidateConnectionString(string connStr, string dbType, ConfigValidationResult result)
        {
            // 基础检查：不能包含明显的占位符
            var placeholders = new[] { "your_password", "your_server", "xxx", "???", "placeholder" };
            if (placeholders.Any(p => connStr.ToLower().Contains(p)))
            {
                result.AddWarning("Database", "ConnStr", "Connection string appears to contain placeholder values");
            }

            // MySQL 特定验证
            if (dbType.Equals("MySql", StringComparison.OrdinalIgnoreCase))
            {
                var lowered = connStr.ToLowerInvariant();
                if (!lowered.Contains("server=") && !lowered.Contains("host="))
                {
                    result.AddWarning("Database", "ConnStr", "MySQL connection string should contain Server or Host");
                }
            }
        }

        private void ValidateJobConfig(AppConfig config, ConfigValidationResult result)
        {
            if (config.Job == null)
            {
                result.AddError("Job", "Job", "Job configuration is missing");
                return;
            }

            if (config.Job.MaxConcurrency <= 0)
            {
                result.AddError("Job", "MaxConcurrency", "MaxConcurrency must be greater than 0");
            }

            if (config.Job.MaxConcurrency > 1000000)
            {
                result.AddWarning("Job", "MaxConcurrency", "MaxConcurrency is very high, this may cause memory issues");
            }

            if (config.Job.TimeOut <= 0)
            {
                result.AddError("Job", "TimeOut", "TimeOut must be greater than 0");
            }

            if (config.Job.Retry?.Retries < 0)
            {
                result.AddError("Job", "Retry.Retries", "Retry count cannot be negative");
            }
        }

        private void ValidateClusterConfig(AppConfig config, ConfigValidationResult result)
        {
            if (config.Cluster == null)
            {
                result.AddError("Cluster", "Cluster", "Cluster configuration is required for Distributed mode");
                return;
            }

            var cluster = config.Cluster;

            // 验证 NodeId
            if (string.IsNullOrWhiteSpace(cluster.NodeId))
            {
                result.AddError("Cluster", "NodeId", "NodeId is required");
            }
            else if (!Regex.IsMatch(cluster.NodeId, @"^[a-zA-Z0-9_-]+$"))
            {
                result.AddError("Cluster", "NodeId", "NodeId can only contain letters, numbers, underscores, and hyphens");
            }

            // 验证 NodeAddress
            if (string.IsNullOrWhiteSpace(cluster.NodeAddress))
            {
                result.AddError("Cluster", "NodeAddress", "NodeAddress is required");
            }
            else
            {
                ValidateAddress(cluster.NodeAddress, "Cluster.NodeAddress", result);
            }

            // 验证节点列表
            if (cluster.Nodes == null || cluster.Nodes.Count == 0)
            {
                result.AddError("Cluster", "Nodes", "At least one node must be configured in the cluster");
            }
            else
            {
                for (int i = 0; i < cluster.Nodes.Count; i++)
                {
                    ValidateAddress(cluster.Nodes[i], $"Cluster.Nodes[{i}]", result);
                }

                // 检查是否有重复节点
                var duplicates = cluster.Nodes.GroupBy(x => x).Where(g => g.Count() > 1).Select(g => g.Key);
                foreach (var dup in duplicates)
                {
                    result.AddError("Cluster", "Nodes", $"Duplicate node address found: {dup}");
                }

                // 检查当前节点是否在列表中
                if (!cluster.Nodes.Contains(cluster.NodeAddress))
                {
                    result.AddWarning("Cluster", "Nodes", "Current NodeAddress is not in the Nodes list");
                }
            }

            // 验证超时设置
            if (cluster.ElectionTimeout < 10)
            {
                result.AddWarning("Cluster", "ElectionTimeout", "ElectionTimeout is very short (< 10s), may cause frequent leader switches");
            }

            if (cluster.HeartbeatInterval <= 0)
            {
                result.AddError("Cluster", "HeartbeatInterval", "HeartbeatInterval must be greater than 0");
            }

            if (cluster.HeartbeatInterval >= cluster.ElectionTimeout)
            {
                result.AddError("Cluster", "HeartbeatInterval", "HeartbeatInterval should be less than ElectionTimeout");
            }

            // 验证分发策略
            var validStrategies = new[] { "RoundRobin", "LeastTasks", "ConsistentHash", "Random" };
            if (!validStrategies.Contains(cluster.DistributionStrategy, StringComparer.OrdinalIgnoreCase))
            {
                result.AddError("Cluster", "DistributionStrategy", $"Invalid strategy: {cluster.DistributionStrategy}. Valid: {string.Join(", ", validStrategies)}");
            }

            // 验证 DllStorage 配置（如果存在）
            if (cluster.DllStorage != null)
            {
                ValidateDllStorage(cluster.DllStorage, result);
            }
        }

        private void ValidateAddress(string address, string property, ConfigValidationResult result)
        {
            // 格式: host:port
            var parts = address.Split(':');
            if (parts.Length != 2)
            {
                result.AddError(property, address, "Address must be in format 'host:port' (e.g., 'localhost:5001')");
                return;
            }

            if (!int.TryParse(parts[1], out int port))
            {
                result.AddError(property, address, "Port must be a valid number");
                return;
            }

            if (port < 1 || port > 65535)
            {
                result.AddError(property, address, $"Port {port} is out of valid range (1-65535)");
            }

            if (port < 1024)
            {
                result.AddWarning(property, address, $"Port {port} is a system port (< 1024), may require elevated privileges");
            }
        }

        private void ValidateDllStorage(DllStorageConfig storage, ConfigValidationResult result)
        {
            if (string.IsNullOrWhiteSpace(storage.Type))
            {
                result.AddError("Cluster.DllStorage", "Type", "DllStorage Type is required");
                return;
            }

            // 引擎只实现了共享目录：Leader 直接把该目录下的文件按 gRPC 发给 Worker
            // （ClusterEngine 只在 type == SharedFolder 时取 path，其它类型拿不到路径，
            // 于是每个下载请求都回"storage not configured"）。以前这里放行 Http 与 Minio，
            // 配上去能通过校验、启动也能成功，直到 Worker 取不到 DLL 才暴露——现在直接拒绝。
            if (!string.Equals(storage.Type, "SharedFolder", StringComparison.OrdinalIgnoreCase))
            {
                result.AddError(
                    "Cluster.DllStorage",
                    "Type",
                    $"Unsupported storage type: {storage.Type}. The engine only implements 'SharedFolder'; " +
                    "other backends would silently serve nothing.");
                return;
            }

            if (storage.Config == null || storage.Config.Count == 0)
            {
                result.AddError("Cluster.DllStorage", "Config", "DllStorage Config is required");
                return;
            }

            if (!storage.Config.ContainsKey("path") || string.IsNullOrWhiteSpace(storage.Config["path"]))
            {
                result.AddError("Cluster.DllStorage.Config", "path", "SharedFolder storage requires 'path' parameter");
            }
        }
    }
}
