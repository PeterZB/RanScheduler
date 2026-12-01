import { after, before, describe, it } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import { CliWorkspace, AddedNode, isProcessAlive } from '../helpers/cli-workspace';
import { MockAdminServer } from '../helpers/mock-admin';
import { expectContains, expectNotContains } from '../helpers/output';

/**
 * 正常路径 E2E：真实 dist/cli.js + 真实 gRPC 客户端，对面是进程内假引擎。
 *
 * 这一组测试按顺序跑（同一个工作区）：前半段节点在跑，最后验证 stop 与 stop 后的 status。
 * 每条断言都只依赖 CLI 输出或假引擎收到的请求，不依赖本机 dotnet / MySQL。
 */
describe('rs one-shot commands against a mock engine', () => {
  let server: MockAdminServer;
  let workspace: CliWorkspace;
  let node: AddedNode;

  before(async () => {
    server = new MockAdminServer();
    const adminPort = await server.start();
    workspace = new CliWorkspace(adminPort);
    node = workspace.addNode('e2e-node');
    // 真实引擎收到 StopEngine 会自己退出；桩引擎用"杀掉占位进程"模拟同一时序
    server.state.onStopEngine = () => workspace.killEngineProcesses();
  });

  after(async () => {
    await server.close();
    await workspace.cleanup();
  });

  it('rs status shows the running node queried over Admin gRPC', async () => {
    const result = await workspace.run(['status']);

    assert.equal(result.code, 0, `status 应以 0 退出：${result.stderr}`);
    expectContains(result.stdout, 'Cluster Status');
    expectContains(result.stdout, 'e2e-node');
    expectContains(result.stdout, 'Single');
    expectContains(result.stdout, 'Running');
    expectContains(result.stdout, 'Active');
    expectContains(result.stdout, 'Ran');
    expectContains(result.stdout, '3');
    expectContains(result.stdout, '1');
    expectNotContains(result.stdout, 'Jobs ran/all');
    expectNotContains(result.stdout, 'No nodes running');
    expectNotContains(result.stdout, 'Offline');
    // 状态来自 gRPC，而不是"pid 文件在就算活着"
    assert.ok(server.callCount('getStatus') >= 1, 'status 应当调用 GetStatus');
  });

  it('rs status no longer renders the runtime column', async () => {
    server.state.status.runtimes = [
      { name: 'python', available: true, version: 'Python 3.14.8' },
      { name: 'java', available: false, version: '' },
    ];
    const result = await workspace.run(['status']);
    assert.equal(result.code, 0, result.stderr);
    expectNotContains(result.stdout, 'Runtimes');
    expectNotContains(result.stdout, 'Py 3.14.8');
  });

  it('rs task list renders jobs with type, name and local next-trigger time', async () => {
    const result = await workspace.run(['task', 'list']);

    assert.equal(result.code, 0, `task list 应以 0 退出：${result.stderr}`);
    expectContains(result.stdout, 'e2e-job-memory');
    expectContains(result.stdout, 'e2e-job-http');
    expectContains(result.stdout, 'Memory');
    expectContains(result.stdout, 'Http');
    expectContains(result.stdout, '2 job(s) on e2e-node');
    // proto 配了 keepCase；按 camelCase 取值会显示一排 undefined（回归点）
    expectNotContains(result.stdout, 'undefined');
    // next_trigger 是 UTC 瞬间，展示时必须转成本地时间，不能直接显示 +00:00
    assert.match(result.stdout, /2026-\d{2}-\d{2} \d{2}:\d{2}:\d{2}/);
    expectNotContains(result.stdout, '+00:00');
  });

  it('rs task list --node targets the requested node', async () => {
    const result = await workspace.run(['task', 'list', '--node', 'e2e-node']);
    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, '2 job(s) on e2e-node');
  });

  it('rs status --json emits machine-readable nodes', async () => {
    const result = await workspace.run(['status', '--json']);
    assert.equal(result.code, 0, result.stderr);
    const parsed = JSON.parse(result.stdout.slice(result.stdout.indexOf('{')));
    assert.equal(parsed.nodes.length, 1);
    assert.equal(parsed.nodes[0].nodeId, 'e2e-node');
  });

  it('rs task list --json emits the raw job list', async () => {
    const result = await workspace.run(['task', 'list', '--json', '--node', 'e2e-node']);
    assert.equal(result.code, 0, result.stderr);
    const parsed = JSON.parse(result.stdout.slice(result.stdout.indexOf('[')));
    assert.equal(parsed.length, 2);
    assert.equal(parsed[0].job_name, 'e2e-job-memory');
  });

  it('rs doctor checks the running node and runtimes', async () => {
    const result = await workspace.run(['doctor']);
    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, 'RanScheduler Doctor');
    expectContains(result.stdout, 'e2e-node Admin reachable');
  });

  it('rs trigger --wait reports the completed execution', async () => {
    server.state.history = {
      job_id: '1759000000000001',
      job_name: 'e2e-job-memory',
      executions: [
        {
          timestamp: String(Math.floor(Date.now() / 1000)),
          status: 'Completed',
          node_id: 'e2e-node',
          execution_time_ms: '42',
          log: 'wait-ok',
        },
      ],
    };

    const result = await workspace.run(['trigger', '--job', '1759000000000001', '--wait', '--node', 'e2e-node']);

    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, 'Completed');
    expectContains(result.stdout, 'wait-ok');
  }, { timeout: 40000 });

  it('rs task history --json emits raw execution records', async () => {
    server.state.history = {
      job_id: '1759000000000001',
      job_name: 'e2e-job-memory',
      executions: [{ timestamp: '1795000000', status: 'Completed', node_id: 'e2e-node', execution_time_ms: '7', log: 'ok' }],
    };
    const result = await workspace.run(['task', 'history', '1759000000000001', '--json', '--node', 'e2e-node']);
    assert.equal(result.code, 0, result.stderr);
    const parsed = JSON.parse(result.stdout.slice(result.stdout.indexOf('{')));
    assert.equal(parsed.executions[0].status, 'Completed');
  }, { timeout: 20000 });

  it('rs task add keeps the full cron expression and sends snake_case fields', async () => {
    const result = await workspace.run([
      'task',
      'add',
      '--name',
      'e2e-added',
      // 这一项在 argv 里就是完整的一个参数；若 CLI 按空格重新拼字符串，引擎只会收到 "0/5"
      '--cron',
      '0/5 * * * * ?',
      '--description',
      'e2e demo',
      '--nodes',
      'e2e-node',
      '--retry',
      '3',
      '--node',
      'e2e-node',
    ]);

    assert.equal(result.code, 0, `task add 应以 0 退出：${result.stderr}`);
    expectContains(result.stdout, 'added successfully');
    expectContains(result.stdout, 'Type: Memory');
    expectContains(result.stdout, 'Cron: 0/5 * * * * ?');

    const request = server.lastCall('addJob');
    assert.ok(request, '应当调用 AddJob');
    assert.equal(request.job_type, 'Memory', '省略 --type 时默认 Memory');
    assert.equal(request.name, 'e2e-added');
    assert.equal(request.cron, '0/5 * * * * ?', 'cron 的空格必须完整传到服务端');
    assert.equal(request.description, 'e2e demo');
    assert.equal(request.allowed_nodes, 'e2e-node');
    assert.equal(request.max_retry, 3);
    assert.equal(request.is_active, true);
    assert.equal(request.run_type, 1);
  });

  it('rs task add maps http flags including the auth enum', async () => {
    const result = await workspace.run([
      'task',
      'add',
      '--name',
      'e2e-http',
      '--cron',
      '0/10 * * * * ?',
      '--type',
      'http',
      '--url',
      'http://127.0.0.1:9/hook',
      '--method',
      'POST',
      '--headers',
      'X-Token: abc',
      '--body',
      '{"ping":true}',
      '--auth',
      'basic',
      '--auth-user',
      'alice',
      '--auth-secret',
      's3cret',
    ]);

    assert.equal(result.code, 0, `task add http 应以 0 退出：${result.stderr}`);
    expectContains(result.stdout, 'Type: Http');

    const request = server.lastCall('addJob');
    assert.ok(request);
    assert.equal(request.job_type, 'Http');
    assert.equal(request.http_url, 'http://127.0.0.1:9/hook');
    assert.equal(request.http_method, 'POST');
    assert.equal(request.http_headers, 'X-Token: abc');
    assert.equal(request.http_body, '{"ping":true}');
    assert.equal(request.http_auth_type, 1, 'basic 映射为 1');
    assert.equal(request.http_auth_username, 'alice');
    assert.equal(request.http_auth_secret, 's3cret');
  });

  it('rs task add maps dll flags', async () => {
    const result = await workspace.run([
      'task',
      'add',
      '--name',
      'e2e-dll',
      '--cron',
      '0/15 * * * * ?',
      '--type',
      'dll',
      '--assembly',
      'My.Jobs',
      '--handler',
      'My.Jobs.Ping::Run',
    ]);

    assert.equal(result.code, 0, `task add dll 应以 0 退出：${result.stderr}`);
    expectContains(result.stdout, 'Type: Dll');

    const request = server.lastCall('addJob');
    assert.ok(request);
    assert.equal(request.job_type, 'Dll');
    assert.equal(request.assembly_name, 'My.Jobs');
    assert.equal(request.handler_name, 'My.Jobs.Ping::Run');
  }, { timeout: 20000 });

  it('rs task add maps external Python flags', async () => {
    const result = await workspace.run([
      'task',
      'add',
      '--name',
      'e2e-python',
      '--cron',
      '0/20 * * * * ?',
      '--type',
      'python',
      '--script',
      'D:/jobs/sample.py',
      '--entry',
      'execute',
      '--args-json',
      '{"env":"test"}',
    ]);

    assert.equal(result.code, 0, `task add python should exit 0: ${result.stderr}`);
    expectContains(result.stdout, 'Type: PythonScript');

    const request = server.lastCall('addJob');
    assert.ok(request);
    assert.equal(request.job_type, 'PythonScript');
    assert.equal(request.artifact_path, 'D:/jobs/sample.py');
    assert.equal(request.handler_name, 'execute');
    assert.equal(request.runtime_args, '{"env":"test"}');
  }, { timeout: 20000 });

  it('rs task add maps timeout, once and concurrency', async () => {
    const result = await workspace.run([
      'task', 'add', '--name', 'e2e-schedule-options', '--cron', '0/10 * * * * ?',
      '--timeout', '45', '--once', '--concurrency', 'forbid', '--node', 'e2e-node',
    ]);
    assert.equal(result.code, 0, result.stderr);
    const request = server.lastCall('addJob');
    assert.equal(request.timeout_seconds, 45);
    assert.equal(request.concurrency_policy, 1);
    assert.equal(request.run_type, 0);
  }, { timeout: 20000 });

  it('rs task history renders executions and sends the real job id', async () => {
    server.state.history = {
      job_id: '1759000000000001',
      job_name: 'e2e-job-memory',
      executions: [
        { timestamp: '1795000000', status: 'Completed', node_id: 'e2e-node', execution_time_ms: '120', log: 'ok' },
        { timestamp: '1795000060', status: 'Failed', node_id: 'e2e-node', execution_time_ms: '0', log: 'boom' },
      ],
    };

    const result = await workspace.run(['task', 'history', '1759000000000001', '--node', 'e2e-node']);

    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, 'e2e-job-memory');
    expectContains(result.stdout, 'Completed');
    expectContains(result.stdout, 'Failed');
    expectContains(result.stdout, 'boom');
    assert.equal(server.lastCall('getJobHistory').job_id, '1759000000000001');
  }, { timeout: 20000 });

  it('rs task update sends only the requested patch fields', async () => {
    const result = await workspace.run([
      'task', 'update', '--id', '1759000000000001',
      '--cron', '0 0/5 * * * ?', '--retry', '4', '--timeout', '60',
      '--concurrency', 'forbid', '--nodes', 'node-02,node-03',
      '--args-json', '{"k":1}', '--node', 'e2e-node',
    ]);

    assert.equal(result.code, 0, result.stderr);
    const request = server.lastCall('updateJob');
    assert.equal(request.job_id, '1759000000000001');
    const patch = JSON.parse(request.patch_json);
    assert.deepEqual(patch, {
      cron: '0 0/5 * * * ?',
      retry: 4,
      timeout: 60,
      concurrency: 1,
      nodes: 'node-02,node-03',
      args: '{"k":1}',
    });
  }, { timeout: 20000 });

  it('rs task enable and disable set active without replacing the job', async () => {
    const disable = await workspace.run(['task', 'disable', '--id', '1759000000000001', '--node', 'e2e-node']);
    assert.equal(disable.code, 0, disable.stderr);
    assert.deepEqual(JSON.parse(server.lastCall('updateJob').patch_json), { active: false });

    const enable = await workspace.run(['task', 'enable', '--id', '1759000000000001', '--node', 'e2e-node']);
    assert.equal(enable.code, 0, enable.stderr);
    assert.deepEqual(JSON.parse(server.lastCall('updateJob').patch_json), { active: true });
  }, { timeout: 20000 });

  it('rs trigger sends the real job id (not 0) and supports -j', async () => {
    const first = await workspace.run(['trigger', '--job', '1759000000000001']);
    assert.equal(first.code, 0, `trigger 应以 0 退出：${first.stderr}`);
    expectContains(first.stdout, 'Trigger Job');
    expectContains(first.stdout, 'e2e-node: Job 1759000000000001 triggered');

    const request = server.lastCall('triggerJob');
    assert.ok(request);
    assert.equal(request.job_id, '1759000000000001');
    assert.notEqual(request.job_id, '0', 'job id 曾经因为 camelCase 被静默丢成 0');

    const alias = await workspace.run(['trigger', '-j', '1759000000000002']);
    assert.equal(alias.code, 0, alias.stderr);
    expectContains(alias.stdout, 'e2e-node: Job 1759000000000002 triggered');
    assert.equal(server.lastCall('triggerJob').job_id, '1759000000000002');
  }, { timeout: 20000 });

  it('rs task rm sends the job id and reports success', async () => {
    const result = await workspace.run(['task', 'rm', '--id', '1759000000000002']);

    assert.equal(result.code, 0, `task rm 应以 0 退出：${result.stderr}`);
    expectContains(result.stdout, 'e2e-node: Job 1759000000000002 removed');

    const request = server.lastCall('removeJob');
    assert.ok(request);
    assert.equal(request.job_id, '1759000000000002');
  });

  it('rs logs --plain streams log lines and exits after --seconds', async () => {
    const result = await workspace.run(['logs', '--plain', '--seconds', '1']);

    assert.equal(result.code, 0, `logs --plain 应以 0 退出：${result.stderr}`);
    expectContains(result.stdout, '# Streaming logs from e2e-node');
    expectContains(result.stdout, 'e2e log line A');
    expectContains(result.stdout, 'e2e log line B');
    expectContains(result.stdout, '# stopped after 1s');
    // 非 TTY 下不能落到 Ink 的 raw mode 路径
    expectNotContains(result.stdout + result.stderr, 'Raw mode is not supported');
    assert.ok(server.callCount('streamLogs') >= 1, '应当订阅 StreamLogs');
  }, { timeout: 20000 });

  it('rs logs --all aggregates the discovered node with a node prefix', async () => {
    const result = await workspace.run(['logs', '--plain', '--seconds', '1', '--all']);

    assert.equal(result.code, 0, `logs --all should exit 0: ${result.stderr}`);
    expectContains(result.stdout, 'Streaming logs from 1 node(s)');
    expectContains(result.stdout, '[e2e-node]');
    expectContains(result.stdout, 'e2e log line A');
    expectContains(result.stdout, 'e2e log line B');
  }, { timeout: 20000 });

  it('rs logs --type job shows only job logs and forwards the filter', async () => {
    const result = await workspace.run(['logs', '--plain', '--seconds', '1', '--type', 'job']);

    assert.equal(result.code, 0, `logs --type job should exit 0: ${result.stderr}`);
    expectContains(result.stdout, 'e2e log line B');
    expectNotContains(result.stdout, 'e2e log line A');

    const request = server.lastCall('streamLogs');
    assert.ok(request, 'should call StreamLogs');
    assert.equal(request.log_type, 'Job', 'log_type should be forwarded to the engine');
  }, { timeout: 20000 });

  it('rs logs --job forwards the job filter and hides other jobs', async () => {
    const result = await workspace.run(['logs', '--plain', '--seconds', '1', '--job', '1759000000000001']);

    assert.equal(result.code, 0, result.stderr);
    const request = server.lastCall('streamLogs');
    assert.equal(request.job_id, '1759000000000001');
    // mock 日志的 job_id 是 0，客户端兜底过滤后不应显示出来
    expectNotContains(result.stdout, 'e2e log line A');
    expectNotContains(result.stdout, 'e2e log line B');
  }, { timeout: 20000 });
  it('rs stop stops the node, removes its pid record and lets the process exit', async () => {
    const pid = workspace.readPid('e2e-node');
    assert.ok(pid, 'stop 之前节点应当有 pid 记录');
    assert.ok(isProcessAlive(pid as number), 'stop 之前占位引擎进程应当活着');

    const result = await workspace.run(['stop']);

    assert.equal(result.code, 0, `stop 应以 0 退出：${result.stderr}`);
    expectContains(result.stdout, 'Stopping Nodes');
    expectContains(result.stdout, '✓ e2e-node: stopped');

    const stopRequest = server.lastCall('stopEngine');
    assert.ok(stopRequest, '应当调用 StopEngine');
    assert.equal(stopRequest.force, false, '默认是优雅停止，不是强杀');

    assert.equal(workspace.readPid('e2e-node'), null, 'pid 文件应当被清掉');
    assert.ok(!fs.existsSync(node.configRecordFile), 'config 记录也应当被清掉');
    assert.ok(await workspace.waitForEngineExit(5000), '占位引擎进程应当已退出');
    assert.ok(!isProcessAlive(pid as number));
  }, { timeout: 20000 });

  it('rs status reports no nodes after the node was stopped', async () => {
    const result = await workspace.run(['status']);
    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, 'No nodes running');
    expectContains(result.stdout, 'start --config');
  });
});
