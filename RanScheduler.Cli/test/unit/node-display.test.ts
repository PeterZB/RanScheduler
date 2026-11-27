import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';

import { mergeNodeStatus, offlineNode } from '../../src/services/nodeDisplay';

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
        total_jobs: '1',
        version: '0.2.0.0',
      }
    );

    assert.equal(node.nodeId, 'node-01');
    assert.equal(node.nodeRole, 'Leader');
    assert.equal(node.engineState, 'Running');
    assert.equal(node.status, 'Running');
    assert.equal(node.uptimeSeconds, 186);
    assert.equal(node.runningJobs, 0);
    assert.equal(node.totalJobs, 1);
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
