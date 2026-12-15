using Grpc.Core;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Log;
using SqlSugar;
using System;
using System.Threading.Tasks;

namespace RanScheduler.Core.Admin
{
    public class AdminServiceHost : IDisposable
    {
        private readonly string _nodeAddress;
        private readonly AbstractEngine _engine;
        private readonly ISqlSugarClient? _db;
        private readonly string? _configuredNodeId;
        private Server? _server;
        private bool _disposed;

        /// <summary>
        /// 创建 Admin 服务宿主。
        /// </summary>
        /// <param name="nodeAddress">节点地址（<c>host:port</c>），Admin 端口 = 端口 + 1000</param>
        /// <param name="engine">被管理的引擎</param>
        /// <param name="db">数据库客户端；内存/无库模式下为 null</param>
        /// <param name="configuredNodeId">
        /// 配置里的 <c>cluster.node_id</c>（或宿主给的兜底名）。
        /// 单机与内存模式不会设置 <see cref="DistributedContext.NodeId"/>，不传这个就只能叫 "single-node"——
        /// 状态表里于是显示不出运维认得的名字。
        /// </param>
        public AdminServiceHost(
            string nodeAddress,
            AbstractEngine engine,
            ISqlSugarClient? db,
            string? configuredNodeId = null)
        {
            _nodeAddress = nodeAddress ?? throw new ArgumentNullException(nameof(nodeAddress));
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _db = db;
            _configuredNodeId = string.IsNullOrWhiteSpace(configuredNodeId) ? null : configuredNodeId.Trim();
        }

        public void Start()
        {
            var adminPort = ParseAdminPort(_nodeAddress);

            // 名字优先级：集群选举出来的节点 id（分布式模式的权威值）→ 配置/宿主给的名字 → 兜底
            var nodeId = !string.IsNullOrEmpty(DistributedContext.NodeId)
                ? DistributedContext.NodeId
                : _configuredNodeId ?? "single-node";

            _server = new Server
            {
                Services =
                {
                    AdminService.BindService(new AdminGrpcService(_engine, _db, nodeId))
                },
                Ports = { new ServerPort("0.0.0.0", adminPort, ServerCredentials.Insecure) }
            };

            _server.Start();
            LoggerManager.LogSystem(LogLevel.Information,
                $"[System] Admin gRPC service started on port {adminPort} (node '{nodeId}')");
        }

        public async Task StopAsync()
        {
            var server = _server;
            if (server == null)
            {
                return;
            }

            // 先清空引用：StopAsync 后再 Dispose 不应再次 Shutdown。
            _server = null;
            await server.ShutdownAsync();
            LoggerManager.LogSystem(LogLevel.Information, "[System] Admin gRPC service stopped");
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                if (_server != null)
                {
                    StopAsync().GetAwaiter().GetResult();
                }
                _disposed = true;
            }
        }

        private static int ParseAdminPort(string nodeAddress)
        {
            if (string.IsNullOrEmpty(nodeAddress)) return 6001;

            var parts = nodeAddress.Split(':');
            if (parts.Length == 2 && int.TryParse(parts[1], out var nodePort))
            {
                return nodePort + 1000;
            }

            return 6001;
        }
    }
}
