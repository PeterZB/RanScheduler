using RanScheduler.Core.Config;
using RanScheduler.Core.Db;
using RanScheduler.Core.Db.Tables;
using RanScheduler.Core.Log;
using SqlSugar;

namespace RanScheduler.Core.Cluster;

public interface ILeaderElection
{
    /// <summary>
    /// 尝试当选：成功返回新任期（epoch，严格递增），未当选返回 0。
    /// </summary>
    Task<long> TryAcquireLeadershipAsync(string nodeId);

    /// <summary>
    /// 续约：仍持有锁时返回当前任期，锁已被他人接管返回 0。
    /// </summary>
    Task<long> RenewLeadershipAsync(string nodeId);

    Task ReleaseLeadershipAsync(string nodeId);
    Task<string?> GetCurrentLeaderAsync();
    Task<bool> IsLeaderAsync(string nodeId);

    /// <summary>
    /// 读取当前有效锁的任期；锁不存在或已过期返回 0。
    /// 传入 nodeId 时只在该锁属于该节点时返回任期，用于确认"我是否还握着这一任期"。
    /// </summary>
    Task<long> GetCurrentEpochAsync(string? nodeId = null);
}

public class LeaderElection : ILeaderElection
{
    private readonly int _electionTimeoutSeconds;

    public LeaderElection(ISqlSugarClient db, ClusterConfig config)
    {
        _electionTimeoutSeconds = config.ElectionTimeout;
    }

    private SqlSugarClient GetDb()
    {
        return DbFactory.GetClient();
    }

    public async Task<long> TryAcquireLeadershipAsync(string nodeId)
    {
        var now = DateTime.UtcNow;
        var expiresAt = now.AddSeconds(_electionTimeoutSeconds);

        try
        {
            using var db = GetDb();
            var existingLock = await db.Queryable<ClusterLeaderLockEntity>().FirstAsync();

            if (existingLock == null)
            {
                await db.Insertable(new ClusterLeaderLockEntity
                {
                    LockId = 1,
                    LeaderNodeId = nodeId,
                    AcquiredAt = now,
                    ExpiresAt = expiresAt,
                    Epoch = 1
                }).ExecuteCommandAsync();
                return 1;
            }

            if (existingLock.ExpiresAt < now)
            {
                // 任期递增写入条件更新：并发当选只有一个能改到行，其余 rowsAffected = 0
                var nextEpoch = existingLock.Epoch + 1;
                var result = await db.Updateable<ClusterLeaderLockEntity>()
                    .SetColumns(x => new ClusterLeaderLockEntity
                    {
                        LeaderNodeId = nodeId,
                        AcquiredAt = now,
                        ExpiresAt = expiresAt,
                        Epoch = nextEpoch
                    })
                    .Where(x => x.LockId == 1 && x.ExpiresAt < now)
                    .ExecuteCommandAsync();

                if (result > 0)
                {
                    LoggerManager.LogSystem(LogLevel.Information, $"[System] Leader 锁由 {nodeId} 接管，任期 epoch={nextEpoch}");
                    return nextEpoch;
                }
            }

            return 0;
        }
        catch (Exception ex)
        {
            // 并发插入撞主键等失败一律按"未当选"处理，不吞掉真正的连接错误日志
            LoggerManager.LogSystem(LogLevel.Warning, $"[System] 当选 Leader 失败（node={nodeId}）：{ex.Message}");
            return 0;
        }
    }

    public async Task<long> RenewLeadershipAsync(string nodeId)
    {
        var expiresAt = DateTime.UtcNow.AddSeconds(_electionTimeoutSeconds);
        using var db = GetDb();
        var result = await db.Updateable<ClusterLeaderLockEntity>()
            .SetColumns(x => new ClusterLeaderLockEntity { ExpiresAt = expiresAt })
            .Where(x => x.LockId == 1 && x.LeaderNodeId == nodeId)
            .ExecuteCommandAsync();

        if (result <= 0)
        {
            return 0;
        }

        var epoch = await GetCurrentEpochAsync(nodeId);
        if (epoch <= 0)
        {
            // 行还在我名下，但锁已过期：不能确认任期，按丢失处理
            return 0;
        }

        return epoch;
    }

    /// <summary>
    /// 主动放弃：把过期时间提前到当前时刻，而不是删除行。
    /// 行必须保留，否则下一任 Leader 的 epoch 会从 1 重新开始，旧任期的台账行可能与新任期撞号。
    /// </summary>
    public async Task ReleaseLeadershipAsync(string nodeId)
    {
        using var db = GetDb();
        await db.Updateable<ClusterLeaderLockEntity>()
            .SetColumns(x => new ClusterLeaderLockEntity { ExpiresAt = DateTime.UtcNow })
            .Where(x => x.LeaderNodeId == nodeId)
            .ExecuteCommandAsync();
        LoggerManager.LogSystem(LogLevel.Information, $"[System] 节点 {nodeId} 主动释放 Leader 锁");
    }

    public async Task<string?> GetCurrentLeaderAsync()
    {
        using var db = GetDb();
        var lockEntity = await db.Queryable<ClusterLeaderLockEntity>()
            .Where(x => x.ExpiresAt > DateTime.UtcNow)
            .FirstAsync();
        return lockEntity?.LeaderNodeId;
    }

    public async Task<bool> IsLeaderAsync(string nodeId)
    {
        var leader = await GetCurrentLeaderAsync();
        return leader == nodeId;
    }

    public async Task<long> GetCurrentEpochAsync(string? nodeId = null)
    {
        try
        {
            using var db = GetDb();
            var lockEntity = await db.Queryable<ClusterLeaderLockEntity>()
                .Where(x => x.LockId == 1 && x.ExpiresAt > DateTime.UtcNow)
                .FirstAsync();

            if (lockEntity == null)
            {
                return 0;
            }

            if (nodeId != null && lockEntity.LeaderNodeId != nodeId)
            {
                return 0;
            }

            return lockEntity.Epoch;
        }
        catch (Exception ex)
        {
            // 读不到锁就无法证明任期有效，按无 Leader 处理（fail-closed）
            LoggerManager.LogSystem(LogLevel.Warning, $"[System] 读取 Leader 任期失败：{ex.Message}");
            return 0;
        }
    }
}
