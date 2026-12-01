import { after, before, describe, it } from 'node:test';
import assert from 'node:assert/strict';
import { CliWorkspace, getFreePort } from '../helpers/cli-workspace';
import { MockAdminServer } from '../helpers/mock-admin';
import { expectContains, expectNotContains } from '../helpers/output';

/**
 * 错误路径 E2E。
 *
 * 分两组：
 *   - 没有引擎在跑时，每条命令都必须给出明确提示，而不是挂住或崩栈；
 *   - 有引擎时，未知节点 / 多节点 stop / 参数校验这些保护性分支要真的生效。
 *
 * 已知限制（见 docs/CLI_TESTING.md）：Ink 一次性面板执行失败时不会把退出码改成非 0，
 * 所以这里对错误输出做断言、对退出码只在明确设计成非 0 的路径（--foreground、logs）上断言。
 */
describe('rs error handling without a running engine', () => {
  let workspace: CliWorkspace;

  before(() => {
    // 没有 pid 文件，CLI 不会尝试连接；6501 只是占位，不会真的被连
    workspace = new CliWorkspace(6501);
  });

  after(async () => {
    await workspace.cleanup();
  });

  it('rs status reports no nodes and hints how to start one', async () => {
    const result = await workspace.run(['status']);
    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, 'No nodes running');
    expectContains(result.stdout, 'start --config');
  });

  it('rs task list explains how to start an engine', async () => {
    const result = await workspace.run(['task', 'list']);
    assert.notEqual(result.code, 0, result.stderr);
    expectContains(result.stdout, 'No nodes running. Start one with `start --config <file>`');
  });

  it('rs task add/rm report that no node is running', async () => {
    const added = await workspace.run(['task', 'add', '--name', 'x', '--cron', '0/5 * * * * ?']);
    assert.notEqual(added.code, 0, added.stderr);
    expectContains(added.stdout, 'No nodes running. Start one with `start --config <file>`');

    const removed = await workspace.run(['task', 'rm', '--id', '1']);
    assert.notEqual(removed.code, 0, removed.stderr);
    expectContains(removed.stdout, 'No nodes running. Start one with `start --config <file>`');
  }, { timeout: 20000 });

  it('rs trigger reports no nodes', async () => {
    const result = await workspace.run(['trigger', '--job', '1']);
    assert.notEqual(result.code, 0, result.stderr);
    expectContains(result.stdout, 'No nodes running');
  });

  it('rs stop reports no nodes', async () => {
    const result = await workspace.run(['stop']);
    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, 'No nodes running');
  });

  it('rs restart reports that there is nothing to restart', async () => {
    const result = await workspace.run(['restart'], { timeoutMs: 15000 });
    assert.notEqual(result.code, 0, result.stderr);
    expectContains(result.stdout, 'No running nodes to restart');
  });

  it('rs logs --plain exits 1 when no node is running', async () => {
    const result = await workspace.run(['logs', '--plain', '--seconds', '1']);
    assert.equal(result.code, 1, '脚本靠退出码判断失败，这条路径必须是 1');
    expectContains(result.stdout, '# No nodes running');
  });

  it('rs logs --plain --node reports an unknown node and exits 1', async () => {
    // 一个节点都没在跑时，subscribeLogs 先报 "No nodes running"（此时没有"已运行节点列表"可展示）
    const result = await workspace.run(['logs', '--plain', '--seconds', '1', '--node', 'ghost']);
    assert.equal(result.code, 1);
    expectContains(result.stdout, '# No nodes running');
  });

  it('rs task add validates required flags before connecting', async () => {
    const missingName = await workspace.run(['task', 'add', '--cron', '0/5 * * * * ?']);
    assert.notEqual(missingName.code, 0, missingName.stderr);
    expectContains(missingName.stdout, 'Missing --name');

    const missingCron = await workspace.run(['task', 'add', '--name', 'x']);
    assert.notEqual(missingCron.code, 0, missingCron.stderr);
    expectContains(missingCron.stdout, 'Missing --cron');
  }, { timeout: 20000 });

  it('rs task rm requires --id', async () => {
    const result = await workspace.run(['task', 'rm']);
    assert.notEqual(result.code, 0, result.stderr);
    expectContains(result.stdout, 'Missing --id');
  });

  it('rs trigger requires --job', async () => {
    const result = await workspace.run(['trigger']);
    assert.notEqual(result.code, 0, result.stderr);
    expectContains(result.stdout, 'Please specify --job');
  });

  it('rs task rejects an unknown action', async () => {
    const result = await workspace.run(['task', 'bogus']);
    assert.notEqual(result.code, 0, result.stderr);
    expectContains(result.stdout, "Unknown task action 'bogus'");
  });

  it('rs prints help text for unknown commands (including --help)', async () => {
    const bogus = await workspace.run(['bogus-command']);
    assert.equal(bogus.code, 0, bogus.stderr);
    expectContains(bogus.stdout, 'Usage: rs <command> [options]');
    expectContains(bogus.stdout, 'Commands:');

    const helpFlag = await workspace.run(['--help']);
    assert.equal(helpFlag.code, 0, helpFlag.stderr);
    expectContains(helpFlag.stdout, 'Usage: rs <command> [options]');
  }, { timeout: 20000 });

  it('rs start --foreground without a config exits 2', async () => {
    const result = await workspace.run(['start', '--foreground']);
    assert.equal(result.code, 2, '缺配置属于用法错误，退出码应为 2');
    // 消息走 stderr；中文断言之外再兜一个 ASCII 片段，避免控制台编码差异造成误报
    expectContains(result.stderr, '--foreground');
  });

  it('rs start --foreground with a missing config exits 1', async () => {
    const result = await workspace.run(['start', 'missing-config.yaml', '--foreground']);
    assert.equal(result.code, 1, '前台启动失败应返回非 0');
    expectContains(result.stderr, 'Config file not found');
  });

  it('rs start with a missing config renders Start Failed', async () => {
    const result = await workspace.run(['start', '--config', 'missing-config.yaml'], { timeoutMs: 20000 });
    assert.notEqual(result.code, 0, result.stderr);
    expectContains(result.stdout, 'Start Failed');
    expectContains(result.stdout, 'Config file not found');
  }, { timeout: 25000 });

  it('one-shot command failures should exit non-zero', async () => {
    const result = await workspace.run(['task', 'add', '--cron', '0/5 * * * * ?']);
    assert.notEqual(result.code, 0, '参数错误时应当用非 0 退出码告诉脚本');
  });
});

describe('rs guards against unknown nodes and multiple nodes', () => {
  let server: MockAdminServer;
  let workspace: CliWorkspace;

  before(async () => {
    server = new MockAdminServer();
    const adminPort = await server.start();
    // 假引擎的 GetStatus 要回报本组节点的 id，否则 status 显示的是 mock-admin 的默认 e2e-node
    server.state.status.node_id = 'guard-node';
    workspace = new CliWorkspace(adminPort);
    workspace.addNode('guard-node');
    server.state.onStopEngine = () => workspace.killEngineProcesses();
  });

  after(async () => {
    await server.close();
    await workspace.cleanup();
  });

  it('rs task list rejects an unknown --node', async () => {
    const result = await workspace.run(['task', 'list', '--node', 'ghost']);
    assert.notEqual(result.code, 0, result.stderr);
    expectContains(result.stdout, 'Node ghost not found. Running: guard-node');
  });

  it('rs trigger rejects an unknown --node', async () => {
    const result = await workspace.run(['trigger', '--job', '1', '--node', 'ghost']);
    assert.notEqual(result.code, 0, result.stderr);
    expectContains(result.stdout, 'Node ghost not found');
  });

  it('rs stop rejects an unknown --node', async () => {
    const result = await workspace.run(['stop', '--node', 'ghost']);
    assert.notEqual(result.code, 0, result.stderr);
    expectContains(result.stdout, 'Node ghost not found. Running: guard-node');
  });

  it('rs restart rejects an unknown --node', async () => {
    const result = await workspace.run(['restart', '--node', 'ghost']);
    assert.notEqual(result.code, 0, result.stderr);
    expectContains(result.stdout, 'Node ghost not found');
  });

  it('rs task add validates http/dll requirements after connecting', async () => {
    const http = await workspace.run([
      'task', 'add', '--name', 'x', '--cron', '0/5 * * * * ?', '--type', 'http',
    ]);
    assert.notEqual(http.code, 0, http.stderr);
    expectContains(http.stdout, 'Http tasks need --url');

    const dll = await workspace.run([
      'task', 'add', '--name', 'x', '--cron', '0/5 * * * * ?', '--type', 'dll',
    ]);
    assert.notEqual(dll.code, 0, dll.stderr);
    expectContains(dll.stdout, 'Dll tasks need --assembly');

    const auth = await workspace.run([
      'task', 'add', '--name', 'x', '--cron', '0/5 * * * * ?', '--type', 'http',
      '--url', 'http://127.0.0.1:9/x', '--auth', 'bogus',
    ]);
    assert.notEqual(auth.code, 0, auth.stderr);
    expectContains(auth.stdout, "Unknown --auth 'bogus'");
  }, { timeout: 25000 });

  it('rs logs --plain --node reports an unknown node and exits 1', async () => {
    const result = await workspace.run(['logs', '--plain', '--seconds', '1', '--node', 'ghost']);
    assert.equal(result.code, 1, '找不到节点属于失败，脚本要靠退出码判断');
    expectContains(result.stdout, '# Node ghost not found. Running: guard-node');
  });

  it('rs status surfaces an unreachable admin port as an error row', async () => {
    // 有 pid 文件、Admin 端口没人监听：面板必须接住 gRPC 失败并继续展示其它节点，
    // 而不是整条命令报错退出或把节点当成 Running。
    const freePort = await getFreePort();
    workspace.addNode('offline', { adminPort: freePort });

    try {
      const result = await workspace.run(['status'], { timeoutMs: 25000 });
      assert.equal(result.code, 0, result.stderr);
      expectContains(result.stdout, 'Cluster Status');
      expectContains(result.stdout, 'guard-node');
      // 有节点被发现时不应再显示 "No nodes running"
      expectNotContains(result.stdout, 'No nodes running');
      // gRPC 连接失败的信息会作为错误列附加在行尾（长文本会折行，所以只断言稳定片段）
      expectContains(result.stdout, 'UNAVAILABLE');
    } finally {
      // 后面的多节点 stop 只留两个节点，免得多出来的 offline 改变提示里的节点数
      workspace.removeNode('offline');
    }
  }, { timeout: 30000 });

  it('rs stop refuses to stop multiple nodes without --node or --all', async () => {
    workspace.addNode('guard-node-2');

    const result = await workspace.run(['stop']);
    assert.notEqual(result.code, 0, result.stderr);
    expectContains(result.stdout, '2 nodes are running');
    expectContains(result.stdout, 'Specify --node');

    // 保护性分支：什么都不该被停掉
    assert.ok(workspace.readPid('guard-node'), 'guard-node 不应被停止');
    assert.ok(workspace.readPid('guard-node-2'), 'guard-node-2 不应被停止');
  }, { timeout: 20000 });

  it('rs stop --all stops every node', async () => {
    const result = await workspace.run(['stop', '--all']);
    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, '✓ guard-node: stopped');
    expectContains(result.stdout, '✓ guard-node-2: stopped');

    assert.equal(workspace.readPid('guard-node'), null);
    assert.equal(workspace.readPid('guard-node-2'), null);
    assert.ok(await workspace.waitForEngineExit(5000), '所有占位引擎进程都应退出');
  }, { timeout: 25000 });
});
