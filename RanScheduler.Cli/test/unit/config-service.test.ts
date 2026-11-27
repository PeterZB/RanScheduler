import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';

import { ConfigService } from '../../src/services/configService';

// generate* 是纯函数：只构造对象、不落盘。这里不调用 saveConfig / listConfigs / loadConfig，
// 因此测试不依赖 config/ 目录状态，也不会写用户配置文件——这是"纯逻辑层"测试的前提。

const JOB_DEFAULTS = {
  max_concurrency: 100,
  time_out: 300,
  dead_lock_detection: 600,
  retry: {
    retries: 3,
    delay: 10,
    exponential_backoff: false,
  },
};

const DB_CONN = 'Server=localhost;Port=3306;Database=ranscheduler;Uid=root;Pwd=secret;';

describe('generateMemoryConfig', () => {
  it('uses mode 0 with a local node address', () => {
    // mode 0 是内存模式；node_address 决定引擎端口（Admin 端口 = 节点端口 + 1000）。
    const config = ConfigService.generateMemoryConfig();
    assert.equal(config.mode, 0);
    assert.deepEqual(config.cluster, { node_address: 'localhost:5001' });
  });

  it('has no database section', () => {
    // 内存模式零依赖：没有 db 段，引擎不会尝试连 MySQL。
    const config = ConfigService.generateMemoryConfig();
    assert.equal(config.db, undefined);
  });

  it('carries the default job settings', () => {
    const config = ConfigService.generateMemoryConfig();
    assert.deepEqual(config.job, JOB_DEFAULTS);
  });
});

describe('generateSingleConfig', () => {
  it('uses mode 1 with the passed connection string', () => {
    // mode 1 是单机模式，必须落库；连接串要原样透传，不能改写用户给的参数。
    const config = ConfigService.generateSingleConfig(DB_CONN);
    assert.equal(config.mode, 1);
    assert.deepEqual(config.db, { log_enabled: false, type: 'MySql', conn_str: DB_CONN });
  });

  it('keeps the single-node address', () => {
    const config = ConfigService.generateSingleConfig(DB_CONN);
    assert.deepEqual(config.cluster, { node_address: 'localhost:5001' });
  });

  it('carries the default job settings', () => {
    const config = ConfigService.generateSingleConfig(DB_CONN);
    assert.deepEqual(config.job, JOB_DEFAULTS);
  });
});

describe('generateClusterConfig', () => {
  it('creates one config per node', () => {
    const configs = ConfigService.generateClusterConfig(3, 5001, DB_CONN);
    assert.equal(configs.length, 3);
    assert.deepEqual(
      configs.map((config) => config.mode),
      [2, 2, 2]
    );
  });

  it('assigns sequential node ids and addresses from the base port', () => {
    // 节点端口必须是 basePort + (i-1)，否则多节点会撞端口；id 与地址要一一对应。
    const configs = ConfigService.generateClusterConfig(3, 5001, DB_CONN);
    assert.deepEqual(
      configs.map((config) => config.cluster?.node_id),
      ['node-01', 'node-02', 'node-03']
    );
    assert.deepEqual(
      configs.map((config) => config.cluster?.node_address),
      ['localhost:5001', 'localhost:5002', 'localhost:5003']
    );
  });

  it('gives every node the complete node list', () => {
    // 集群配置里每个节点都要知道全部节点，否则选主/任务分发会残缺。
    const configs = ConfigService.generateClusterConfig(2, 6001, DB_CONN);
    const expectedNodes = ['localhost:6001', 'localhost:6002'];
    for (const config of configs) {
      assert.deepEqual(config.cluster?.nodes, expectedNodes);
    }
  });

  it('gives every node its own dll storage directory', () => {
    // DLL 存储目录按节点区分，避免多个节点往同一目录写同名文件。
    const configs = ConfigService.generateClusterConfig(2, 5001, DB_CONN);
    assert.deepEqual(
      configs.map((config) => config.cluster?.dll_storage),
      [
        { type: 'SharedFolder', config: { path: './dll-store/node1' } },
        { type: 'SharedFolder', config: { path: './dll-store/node2' } },
      ]
    );
  });

  it('passes the connection string and job defaults to every node', () => {
    const configs = ConfigService.generateClusterConfig(2, 5001, DB_CONN);
    for (const config of configs) {
      assert.deepEqual(config.db, { log_enabled: false, type: 'MySql', conn_str: DB_CONN });
      assert.deepEqual(config.job, JOB_DEFAULTS);
    }
  });

  it('returns an empty array when no nodes are requested', () => {
    assert.deepEqual(ConfigService.generateClusterConfig(0, 5001, DB_CONN), []);
  });
});
