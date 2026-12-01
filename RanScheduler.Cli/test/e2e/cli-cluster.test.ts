import { after, before, describe, it } from 'node:test';
import assert from 'node:assert/strict';
import { CliWorkspace } from '../helpers/cli-workspace';
import { MockAdminServer } from '../helpers/mock-admin';
import { expectContains, expectNotContains } from '../helpers/output';

/**
 * 分布式（集群）模式的 CLI E2E。
 *
 * 这里不启动真引擎：三个节点的 Admin 端口各由一个进程内假引擎监听，CLI 仍然走真实的
 * 节点发现（logs/*.pid + <nodeId>.config）与真实 gRPC 调用。覆盖的是**分布式场景下 CLI
 * 与多节点交互的契约**：多节点状态展示、--node 定向、多节点 stop 守卫、单节点停机、
 * Leader 失联后的视图与降级。
 *
 * 选举本身（任期、fencing、台账）不在这里验证：那是引擎/数据库的证据，
 * 由 RanScheduler.Core.Tests 的 *LeaderResolution* / *AssignmentRecovery* 单测与真集群回归
 * （scripts/test-cluster-regression.ps1）负责。CLI 只保证"正确地呈现与路由"。
 */

const CLUSTER_NODES = ['node-01', 'node-02', 'node-03'] as const;
type ClusterNodeId = (typeof CLUSTER_NODES)[number];

function countOf(text: string, needle: string): number {
  return text.split(needle).length - 1;
}

interface ClusterFixture {
  servers: Record<ClusterNodeId, MockAdminServer>;
  ports: Record<ClusterNodeId, number>;
  workspace: CliWorkspace;
}

/** 起 3 个假引擎（各自独立 Admin 端口），并造 3 个"运行中的节点"。 */
async function startClusterFixture(): Promise<ClusterFixture> {
  const servers = {} as Record<ClusterNodeId, MockAdminServer>;
  const ports = {} as Record<ClusterNodeId, number>;

  for (const nodeId of CLUSTER_NODES) {
    const server = new MockAdminServer();
    ports[nodeId] = await server.start();
    servers[nodeId] = server;
  }

  const workspace = new CliWorkspace(ports['node-01']);
  const addresses = CLUSTER_NODES.map((nodeId) => `localhost:${ports[nodeId] - 1000}`);

  const roles: Record<ClusterNodeId, string> = {
    'node-01': 'Leader',
    'node-02': 'Worker',
    'node-03': 'Worker',
  };

  for (const nodeId of CLUSTER_NODES) {
    workspace.addNode(nodeId, {
      adminPort: ports[nodeId],
      mode: 2,
      nodeIdInConfig: nodeId,
      clusterNodes: addresses,
    });

    servers[nodeId].state.status = {
      node_id: nodeId,
      node_role: roles[nodeId],
      engine_state: 'Running',
      uptime_seconds: 3600,
      running_jobs: nodeId === 'node-01' ? 2 : 0,
      total_jobs: 5,
      version: '0.2.0',
    };

    // 每个假引擎只负责让"自己这个节点"的占位进程退出，模拟真实节点各自停机
    servers[nodeId].state.onStopEngine = () => workspace.killNode(nodeId);
  }

  // 节点各自的 GetJobs 返回不同任务：--node 定向错了就会拿到别人的清单
  servers['node-01'].state.jobs = [
    { job_id: '1759000000000101', job_name: 'leader-job', job_type: 'Dll', status: 'Active', next_trigger: '2026-11-25T12:00:00+00:00', retry_count: 0 },
    { job_id: '1759000000000102', job_name: 'leader-job-2', job_type: 'Http', status: 'Active', next_trigger: '2026-11-25T12:05:00+00:00', retry_count: 1 },
  ];
  servers['node-02'].state.jobs = [
    { job_id: '1759000000000201', job_name: 'worker-two-job', job_type: 'Memory', status: 'Active', next_trigger: '2026-11-25T12:00:00+00:00', retry_count: 0 },
  ];
  servers['node-03'].state.jobs = [];

  return { servers, ports, workspace };
}

async function closeClusterFixture(fixture: ClusterFixture): Promise<void> {
  for (const nodeId of CLUSTER_NODES) {
    await fixture.servers[nodeId].close();
  }
  await fixture.workspace.cleanup();
}

describe('rs operates against a three-node distributed cluster', () => {
  let fixture: ClusterFixture;

  before(async () => {
    fixture = await startClusterFixture();
  });

  after(async () => {
    await closeClusterFixture(fixture);
  });

  it('rs status lists every node with its role and state', async () => {
    const result = await fixture.workspace.run(['status']);

    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, 'Cluster Status');
    for (const nodeId of CLUSTER_NODES) {
      expectContains(result.stdout, nodeId);
    }
    // 一个 Leader、两个 Worker，三行都是 Running —— 这是分布式集群最核心的稳态视图
    assert.equal(countOf(result.stdout, 'Leader'), 1, `应只有一个 Leader：\n${result.stdout}`);
    assert.equal(countOf(result.stdout, 'Worker'), 2, `应有两个 Worker：\n${result.stdout}`);
    assert.equal(countOf(result.stdout, 'Running'), 3, `应有三个 Running：\n${result.stdout}`);
    expectNotContains(result.stdout, 'No nodes running');
    expectNotContains(result.stdout, 'Offline');

    for (const nodeId of CLUSTER_NODES) {
      assert.ok(fixture.servers[nodeId].callCount('getStatus') >= 1, `status 应查询 ${nodeId}`);
    }
  });

  it('rs task list --node reads exactly the targeted node', async () => {
    const before02 = fixture.servers['node-02'].callCount('getJobs');
    const before01 = fixture.servers['node-01'].callCount('getJobs');
    const before03 = fixture.servers['node-03'].callCount('getJobs');

    const result = await fixture.workspace.run(['task', 'list', '--node', 'node-02']);

    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, 'worker-two-job');
    expectContains(result.stdout, '1 job(s) on node-02');
    expectNotContains(result.stdout, 'leader-job');

    assert.equal(fixture.servers['node-02'].callCount('getJobs'), before02 + 1);
    assert.equal(fixture.servers['node-01'].callCount('getJobs'), before01);
    assert.equal(fixture.servers['node-03'].callCount('getJobs'), before03);
  });

  it('rs task add --node adds the job on the targeted node only', async () => {
    const before = {
      'node-01': fixture.servers['node-01'].callCount('addJob'),
      'node-02': fixture.servers['node-02'].callCount('addJob'),
      'node-03': fixture.servers['node-03'].callCount('addJob'),
    };

    const result = await fixture.workspace.run([
      'task', 'add',
      '--name', 'distributed-added',
      '--cron', '0/10 * * * * ?',
      '--type', 'memory',
      '--node', 'node-03',
    ]);

    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, 'Node: node-03');
    expectContains(result.stdout, 'Type: Memory');

    const request = fixture.servers['node-03'].lastCall('addJob');
    assert.ok(request, 'AddJob 应发到 node-03');
    assert.equal(request.cron, '0/10 * * * * ?');
    assert.equal(fixture.servers['node-01'].callCount('addJob'), before['node-01']);
    assert.equal(fixture.servers['node-02'].callCount('addJob'), before['node-02']);
  }, { timeout: 20000 });

  it('rs trigger --node --job triggers on the targeted node with the real job id', async () => {
    const result = await fixture.workspace.run([
      'trigger', '--job', '1759000000000101', '--node', 'node-01',
    ]);

    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, 'node-01: Job 1759000000000101 triggered');

    const request = fixture.servers['node-01'].lastCall('triggerJob');
    assert.ok(request);
    assert.equal(request.job_id, '1759000000000101');
    assert.notEqual(request.job_id, '0');
  }, { timeout: 20000 });

  it('rs stop refuses to stop a three-node cluster without --node or --all', async () => {
    const before = {
      'node-01': fixture.servers['node-01'].callCount('stopEngine'),
      'node-02': fixture.servers['node-02'].callCount('stopEngine'),
      'node-03': fixture.servers['node-03'].callCount('stopEngine'),
    };

    const result = await fixture.workspace.run(['stop']);

    assert.notEqual(result.code, 0, result.stderr);
    expectContains(result.stdout, '3 nodes are running');
    expectContains(result.stdout, 'Specify --node');
    for (const nodeId of CLUSTER_NODES) {
      assert.ok(fixture.workspace.readPid(nodeId), `${nodeId} 不应被停止`);
      assert.equal(fixture.servers[nodeId].callCount('stopEngine'), before[nodeId]);
    }
  }, { timeout: 20000 });

  it('rs stop --node stops only the named node and leaves the cluster running', async () => {
    const result = await fixture.workspace.run(['stop', '--node', 'node-02']);

    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, '✓ node-02: stopped');

    const request = fixture.servers['node-02'].lastCall('stopEngine');
    assert.ok(request);
    assert.equal(request.force, false);

    assert.equal(fixture.workspace.readPid('node-02'), null, 'node-02 的 pid 记录应被清掉');
    assert.ok(await fixture.workspace.waitForNodeExit('node-02', 5000), 'node-02 占位进程应退出');
    // 其余两个节点必须毫发无损
    assert.ok(fixture.workspace.readPid('node-01'), 'node-01 仍应在跑');
    assert.ok(fixture.workspace.readPid('node-03'), 'node-03 仍应在跑');
  }, { timeout: 20000 });

  it('rs status shows the remaining two nodes after one worker stopped', async () => {
    const result = await fixture.workspace.run(['status']);

    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, 'node-01');
    expectContains(result.stdout, 'node-03');
    expectNotContains(result.stdout, 'node-02');
    assert.equal(countOf(result.stdout, 'Leader'), 1);
    assert.equal(countOf(result.stdout, 'Worker'), 1);
    assert.equal(countOf(result.stdout, 'Running'), 2);
  });

  it('rs stop --all stops the remaining nodes and clears every pid record', async () => {
    const result = await fixture.workspace.run(['stop', '--all']);

    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, '✓ node-01: stopped');
    expectContains(result.stdout, '✓ node-03: stopped');

    assert.equal(fixture.workspace.readPid('node-01'), null);
    assert.equal(fixture.workspace.readPid('node-03'), null);
    assert.ok(await fixture.workspace.waitForEngineExit(5000));
  }, { timeout: 20000 });
});

describe('rs reflects post-failover cluster state after the leader dies', () => {
  let fixture: ClusterFixture;

  before(async () => {
    fixture = await startClusterFixture();
  });

  after(async () => {
    await closeClusterFixture(fixture);
  });

  it('baseline: one leader and two workers are visible', async () => {
    const result = await fixture.workspace.run(['status']);
    assert.equal(result.code, 0, result.stderr);
    assert.equal(countOf(result.stdout, 'Leader'), 1);
    assert.equal(countOf(result.stdout, 'Worker'), 2);
    assert.equal(countOf(result.stdout, 'Running'), 3);
  });

  it('after the leader process dies, status drops the stale pid and shows the new leader role', async () => {
    // 真实故障转移：Leader 进程崩溃 → 数据库租约到期 → 另一个节点以 epoch+1 当选。
    // 对 CLI 来说可见的结果是：旧节点的 pid 记录变陈旧（被清理），新 Leader 的 GetStatus 报 Leader。
    fixture.workspace.killNode('node-01');
    assert.ok(await fixture.workspace.waitForNodeExit('node-01', 5000), 'leader 占位进程应退出');
    fixture.servers['node-02'].state.status = {
      ...fixture.servers['node-02'].state.status,
      node_role: 'Leader',
      uptime_seconds: 30,
    };

    const result = await fixture.workspace.run(['status']);

    assert.equal(result.code, 0, result.stderr);
    expectNotContains(result.stdout, 'node-01'); // 陈旧 pid 会被 getDiscoveredNodes 清掉
    expectContains(result.stdout, 'node-02');
    expectContains(result.stdout, 'node-03');
    assert.equal(countOf(result.stdout, 'Leader'), 1, `新 Leader 应可见：\n${result.stdout}`);
    assert.equal(countOf(result.stdout, 'Worker'), 1);
    assert.equal(countOf(result.stdout, 'Running'), 2);
    expectNotContains(result.stdout, 'Offline');
  }, { timeout: 20000 });

  it('CLI operations keep working against the new leader', async () => {
    const listed = await fixture.workspace.run(['task', 'list', '--node', 'node-02']);
    assert.equal(listed.code, 0, listed.stderr);
    expectContains(listed.stdout, 'worker-two-job');

    const triggered = await fixture.workspace.run(['trigger', '--job', '1759000000000201', '--node', 'node-02']);
    assert.equal(triggered.code, 0, triggered.stderr);
    expectContains(triggered.stdout, 'node-02: Job 1759000000000201 triggered');
    assert.equal(fixture.servers['node-02'].lastCall('triggerJob').job_id, '1759000000000201');
  }, { timeout: 25000 });

  it('the dead leader is no longer addressable by --node', async () => {
    const result = await fixture.workspace.run(['task', 'list', '--node', 'node-01']);
    assert.notEqual(result.code, 0, result.stderr);
    expectContains(result.stdout, 'Node node-01 not found');
  });

  it('rs stop --all cleans up the surviving nodes', async () => {
    const result = await fixture.workspace.run(['stop', '--all']);
    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, '✓ node-02: stopped');
    expectContains(result.stdout, '✓ node-03: stopped');

    assert.equal(fixture.workspace.readPid('node-02'), null);
    assert.equal(fixture.workspace.readPid('node-03'), null);
    assert.ok(await fixture.workspace.waitForEngineExit(5000));
  }, { timeout: 20000 });
});
