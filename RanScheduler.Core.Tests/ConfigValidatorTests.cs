using FluentAssertions;
using RanScheduler.Core.Config;
using RanScheduler.Core.Config.Validation;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// 数据库类型相关的配置校验口径。
    /// </summary>
    public class ConfigValidatorTests
    {
        [Theory]
        [InlineData("MySql")]
        [InlineData("mysql")]
        [InlineData("SqlServer")]
        [InlineData("sqlserver")]
        [InlineData("PostgreSQL")]
        [InlineData("postgresql")]
        [InlineData("Sqlite")]
        [InlineData("sqlite")]
        [InlineData("Oracle")]
        [InlineData("oracle")]
        public void Validate_ShouldAcceptDatabaseTypeIgnoringCase(string dbType)
        {
            var result = new ConfigValidator().Validate(Config(mode: 1, dbType));

            result.Errors.Should().NotContain(error =>
                error.Property == "Type" && error.Message.StartsWith("Invalid database type"));
        }

        [Fact]
        public void Validate_ShouldRejectSqliteInDistributedMode()
        {
            var result = new ConfigValidator().Validate(Config(mode: 2, "Sqlite"));

            result.Errors.Should().Contain(error =>
                error.Property == "Type" && error.Message.Contains("only supported in mode 1"));
        }

        [Fact]
        public void Validate_ShouldAcceptSqliteInSingleDbMode()
        {
            var result = new ConfigValidator().Validate(Config(mode: 1, "Sqlite"));

            // 文档口径是"SQLite 仅适用于单机部署"，单机模式下必须放行
            result.Errors.Should().NotContain(error => error.Message.Contains("only supported in mode 1"));
        }

        [Theory]
        [InlineData("Http")]
        [InlineData("Minio")]
        [InlineData("S3")]
        public void Validate_ShouldRejectDllStorageTypesTheEngineCannotServe(string storageType)
        {
            var config = Config(mode: 2, "MySql");
            config.Cluster = new ClusterConfig
            {
                NodeId = "node-01",
                NodeAddress = "localhost:5001",
                Nodes = new List<string> { "localhost:5001", "localhost:5002", "localhost:5003" },
                DllStorage = new DllStorageConfig
                {
                    Type = storageType,
                    Config = new Dictionary<string, string> { ["baseUrl"] = "http://dlls:8080/api/dlls" }
                }
            };

            var result = new ConfigValidator().Validate(config);

            // 引擎只在 type == SharedFolder 时取 path，其它类型每个下载请求都会回"storage not configured"，
            // 所以必须在配置校验阶段就拒绝，而不是等 Worker 取不到 DLL
            result.Errors.Should().Contain(error =>
                error.Property == "Type" && error.Message.Contains("only implements 'SharedFolder'"));
        }

        [Fact]
        public void Validate_ShouldAcceptSharedFolderDllStorageWithAPath()
        {
            var config = Config(mode: 2, "MySql");
            config.Cluster = new ClusterConfig
            {
                NodeId = "node-01",
                NodeAddress = "localhost:5001",
                Nodes = new List<string> { "localhost:5001", "localhost:5002", "localhost:5003" },
                DllStorage = new DllStorageConfig
                {
                    Type = "SharedFolder",
                    Config = new Dictionary<string, string> { ["path"] = "./dll-store/node1" }
                }
            };

            var result = new ConfigValidator().Validate(config);

            result.Errors.Should().NotContain(error => error.Message.Contains("DllStorage") || error.Message.Contains("storage"));
        }

        private static AppConfig Config(int mode, string dbType)
        {
            return new AppConfig
            {
                Mode = mode,
                Db = new AppDatabase { Type = dbType, ConnStr = "Data Source=/tmp/ranscheduler.db" },
            };
        }
    }
}
