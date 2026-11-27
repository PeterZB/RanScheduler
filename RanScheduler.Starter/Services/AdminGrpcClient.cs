using Grpc.Core;
using RanScheduler.Starter.Admin;
using System;
using System.Threading.Tasks;

namespace RanScheduler.Starter.Services
{
    public class AdminGrpcClient : IDisposable
    {
        private readonly Channel _channel;
        private readonly AdminService.AdminServiceClient _client;

        public AdminGrpcClient(string host, int port)
        {
            _channel = new Channel($"{host}:{port}", ChannelCredentials.Insecure);
            _client = new AdminService.AdminServiceClient(_channel);
        }

        public async Task<EngineStatus?> GetStatusAsync()
        {
            try
            {
                return await _client.GetStatusAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(5));
            }
            catch
            {
                return null;
            }
        }

        public async Task<bool> StopEngineAsync(bool force = false)
        {
            try
            {
                var result = await _client.StopEngineAsync(new StopRequest { Force = force }, deadline: DateTime.UtcNow.AddSeconds(10));
                return result.Success;
            }
            catch
            {
                return false;
            }
        }

        public void Dispose()
        {
            _channel.ShutdownAsync().Wait(TimeSpan.FromSeconds(2));
        }
    }
}
