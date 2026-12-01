using RanScheduler.Core.Cluster;
using RanScheduler.Core.Config;
using RanScheduler.Core.Db.Tables;
using RanScheduler.Core.Job;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// LeastTasks 在负载相同（TaskCount 都为 0）时必须轮询，不能永远选同一个 Worker。
    /// </summary>
    public class JobDistributorSelectionTests
    {
        [Fact]
        public void LeastTasks_ShouldRotateAmongEquallyLoadedWorkers()
        {
            var distributor = new JobDistributor(null!, new ClusterConfig
            {
                DistributionStrategy = "LeastTasks",
                NodeOfflineSeconds = 30,
            });

            var workers = new List<ClusterNodeEntity>
            {
                new() { NodeId = "node-01", TaskCount = 0 },
                new() { NodeId = "node-02", TaskCount = 0 },
                new() { NodeId = "node-03", TaskCount = 0 },
            };

            var picks = Enumerable.Range(0, 6)
                .Select(_ => distributor.SelectWorkerForJob(null!, null, workers))
                .ToList();

            Assert.Equal(3, picks.Distinct().Count());
            foreach (var nodeId in new[] { "node-01", "node-02", "node-03" })
            {
                Assert.Equal(2, picks.Count(p => p == nodeId));
            }
        }
        [Fact]
        public void PythonJob_ShouldSkipWorkersWithoutPythonCapability()
        {
            var distributor = new JobDistributor(null!, new ClusterConfig
            {
                DistributionStrategy = "LeastTasks",
                NodeOfflineSeconds = 30,
            });

            var workers = new List<ClusterNodeEntity>
            {
                new() { NodeId = "node-01", TaskCount = 0, Metrics = "{\"runtime_python\":\"Python 3.14.8\"}" },
                new() { NodeId = "node-02", TaskCount = 0, Metrics = "{\"runtime_python\":\"\"}" },
                new() { NodeId = "node-03", TaskCount = 0, Metrics = "{\"runtime_python\":\"\"}" },
            };

            var job = new TimeJob(1, "python-job", "0/10 * * * * ?")
            {
                JobSourceType = JobType.PythonScript,
            };

            for (var i = 0; i < 4; i++)
            {
                Assert.Equal("node-01", distributor.SelectWorkerForJob(job, null, workers));
            }
        }
    }
}
