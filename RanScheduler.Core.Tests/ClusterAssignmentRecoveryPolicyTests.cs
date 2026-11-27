using FluentAssertions;
using RanScheduler.Core.Cluster;
using RanScheduler.Core.Config;
using RanScheduler.Core.Db.Tables;
using System;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// 台账回收判定（纯函数，不连库）：租约到期、节点失联、失败重试与任期变更四类分支。
    /// </summary>
    [Collection("StaticStateTests")]
    public class ClusterAssignmentRecoveryPolicyTests
    {
        private static readonly DateTime Now = new DateTime(2026, 9, 10, 12, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

        private static JobAssignmentEntity Row(
            AssignmentStatus status,
            int retryCount = 0,
            long epoch = 7,
            DateTime? assignedAt = null,
            DateTime? claimedAt = null)
        {
            return new JobAssignmentEntity
            {
                AssignmentId = 1,
                JobId = 42,
                FiringTime = 1_700_000_000_000,
                NodeId = "node-1",
                Status = (int)status,
                RetryCount = retryCount,
                Epoch = epoch,
                AssignedAt = assignedAt ?? Now.AddMinutes(-1),
                ClaimedAt = claimedAt,
            };
        }

        private static AssignmentRecoveryDecision Decide(
            JobAssignmentEntity row,
            bool nodeUnavailable = false,
            int maxRetries = 3,
            long currentEpoch = 7)
        {
            return AssignmentRecoveryPolicy.Decide(row, Now, currentEpoch, Lease, maxRetries, nodeUnavailable);
        }

        [Fact]
        public void CompletedRow_ShouldNeverBeRecovered()
        {
            Decide(Row(AssignmentStatus.Completed, assignedAt: Now.AddHours(-1)))
                .Action.Should().Be(AssignmentRecoveryAction.None);
        }

        [Fact]
        public void ExecutingWithinLeaseOnHealthyNode_ShouldBeLeftAlone()
        {
            Decide(Row(AssignmentStatus.Executing, claimedAt: Now.AddSeconds(-30)))
                .Action.Should().Be(AssignmentRecoveryAction.None);
        }

        [Fact]
        public void ExecutingBeyondLease_ShouldBeRedispatched()
        {
            var decision = Decide(Row(AssignmentStatus.Executing, claimedAt: Now.AddMinutes(-6)));

            decision.Action.Should().Be(AssignmentRecoveryAction.Redispatch);
            decision.Reason.Should().Contain("租约");
        }

        [Fact]
        public void ExecutingFromStaleEpochWithinLease_ShouldNotBeDuplicated()
        {
            // 旧 Leader 派出的行正在被执行：任期变了也不能再派一次，否则同一 firing 双执行
            Decide(Row(AssignmentStatus.Executing, epoch: 6, claimedAt: Now.AddSeconds(-30)))
                .Action.Should().Be(AssignmentRecoveryAction.None);
        }

        [Fact]
        public void AssignedFromStaleEpoch_ShouldBeAdoptedWithoutConsumingRetry()
        {
            var decision = Decide(Row(AssignmentStatus.Assigned, epoch: 6));

            decision.Action.Should().Be(AssignmentRecoveryAction.AdoptEpoch);
        }

        [Fact]
        public void FailedWithRetryBudget_ShouldBeRedispatched()
        {
            Decide(Row(AssignmentStatus.Failed, retryCount: 1))
                .Action.Should().Be(AssignmentRecoveryAction.Redispatch);
        }

        [Fact]
        public void FailedWithoutRetryBudget_ShouldStayTerminal()
        {
            Decide(Row(AssignmentStatus.Failed, retryCount: 3))
                .Action.Should().Be(AssignmentRecoveryAction.None);
        }

        [Fact]
        public void UnavailableNodeWithinLease_ShouldBeRedispatched()
        {
            Decide(Row(AssignmentStatus.Executing, retryCount: 1, claimedAt: Now.AddSeconds(-30)), nodeUnavailable: true)
                .Action.Should().Be(AssignmentRecoveryAction.Redispatch);
        }

        [Fact]
        public void UnavailableNodeWithoutRetryBudget_ShouldBeGivenUp()
        {
            var decision = Decide(
                Row(AssignmentStatus.Executing, retryCount: 3, claimedAt: Now.AddSeconds(-30)),
                nodeUnavailable: true);

            decision.Action.Should().Be(AssignmentRecoveryAction.GiveUp);
        }

        [Fact]
        public void IsLeaseExpired_ShouldUseClaimTimeForExecutingRows()
        {
            // 分配很早但最近才认领：租约从认领时刻算起
            var row = Row(AssignmentStatus.Executing, assignedAt: Now.AddHours(-1), claimedAt: Now.AddSeconds(-10));

            AssignmentRecoveryPolicy.IsLeaseExpired(row, Now, Lease).Should().BeFalse();
        }
    }
}
