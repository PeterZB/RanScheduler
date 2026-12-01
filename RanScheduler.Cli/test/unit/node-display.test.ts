import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';

import { mergeNodeStatus, offlineNode, summarizeNodes, formatRuntimeLabels, formatRuntimeStatus } from '../../src/services/nodeDisplay';

// `rs monitor` 的节点名必须以引擎自报的 cluster.node_id 为准。
// 旧版把配置文件名当节点名，于是 `rs start --config cluster.yaml` 在 monitor 里显示
// "cluster"，而真正的 node-01 不出现；同时 Port 因为发现记录里没有 port 字段而是空白。
// 这里把合并/兜底规则钉死，避免再回退。

describe('mergeNodeStatus', () => {
  it('uses the engine-reported node_id instead of the pid-file / config filename', () => {
    const node = mergeNodeStatus(
      { nodeId: 'cluster', pid: 26452, adminPort: 6001 },
      {
        node_id: 'node-01',
        node_role: 'Leader',
        engine_state: 'Running',
        uptime_seconds: '186',
        running_jobs: '0',
        executed_jobs: '2',
        total_executions: '240',
        total_jobs: '2',
        runtimes: [
          { name: 'python', available: true, version: 'Python 3.14.8' },
          { name: 'java', available: false, version: '', error: 'not found' },
        ],
        version: '0.2.0.0',
      }
    );

    assert.equal(node.nodeId, 'node-01');
    assert.equal(node.nodeRole, 'Leader');
    assert.equal(node.engineState, 'Running');
    assert.equal(node.status, 'Running');
    assert.equal(node.uptimeSeconds, 186);
    assert.equal(node.runningJobs, 0);
    assert.equal(node.executedJobs, 2);
    assert.equal(node.executions, 240);
    assert.equal(node.totalJobs, 2);
    assert.equal(node.runtimes.length, 2);
    assert.equal(formatRuntimeLabels(node.runtimes), 'Python 3.14.8  ·  Java ✗');
    assert.equal(formatRuntimeStatus(node.runtimes), 'Py 3.14.8 · J✗');
    assert.equal(node.version, '0.2.0.0');
  });

  it('derives the node port from the admin port', () => {
    // 引擎约定 Admin 端口 = 节点端口 + 1000；本地发现只记录 adminPort
    const node = mergeNodeStatus({ nodeId: 'x', pid: 1, adminPort: 6001 }, { node_id: 'node-01' });
    assert.equal(node.port, 5001);
    assert.equal(node.adminPort, 6001);
  });

  it('falls back to the discovered id when the engine reports no node_id', () => {
    const node = mergeNodeStatus({ nodeId: 'cluster', pid: 1, adminPort: 6001 }, {});
    assert.equal(node.nodeId, 'cluster');
    assert.equal(node.nodeRole, 'Unknown');
    assert.equal(node.engineState, 'Unknown');
    assert.equal(node.uptimeSeconds, 0);
    assert.equal(node.runningJobs, 0);
    assert.equal(node.executedJobs, 0);
    assert.equal(node.executions, 0);
    assert.equal(node.totalJobs, 0);
  });

  it('ignores a blank node_id', () => {
    const node = mergeNodeStatus({ nodeId: 'cluster', pid: 1, adminPort: 6001 }, { node_id: '   ' });
    assert.equal(node.nodeId, 'cluster');
  });

  it('trims the reported node_id', () => {
    const node = mergeNodeStatus({ nodeId: 'cluster', pid: 1, adminPort: 6001 }, { node_id: '  node-01  ' });
    assert.equal(node.nodeId, 'node-01');
  });
});

describe('summarizeNodes', () => {
  it('reports cluster Active Jobs once, not sum across nodes', () => {
    const makeNode = (id: string, ran: number, executions: number) => ({
      ...mergeNodeStatus({ nodeId: id, pid: 1, adminPort: 6001 }, {
        node_id: id,
        running_jobs: '0',
        executed_jobs: String(ran),
        total_executions: String(executions),
        total_jobs: '2',
      }),
    });

    const summary = summarizeNodes([
      makeNode('node-01', 2, 26),
      makeNode('node-02', 0, 0),
      makeNode('node-03', 0, 0),
    ]);

    assert.equal(summary.running, 3);
    assert.equal(summary.activeJobs, 2, 'Active Jobs 是集群共享值，不能 3 个节点求和成 6');
    assert.equal(summary.ran, 2);
    assert.equal(summary.executions, 26);
  });
});

describe('offlineNode', () => {
  it('keeps the discovered identity and marks the node Offline with the gRPC error', () => {
    const node = offlineNode(
      { nodeId: 'cluster', pid: 26452, adminPort: 6001 },
      '14 UNAVAILABLE: No connection established'
    );

    assert.equal(node.nodeId, 'cluster');
    assert.equal(node.status, 'Offline');
    assert.equal(node.engineState, 'Offline');
    assert.equal(node.nodeRole, 'Unknown');
    assert.equal(node.port, 5001);
    assert.equal(node.uptimeSeconds, 0);
    assert.match(node.error ?? '', /UNAVAILABLE/);
  });
});
