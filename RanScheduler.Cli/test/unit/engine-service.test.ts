import { after, before, describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import * as nodeModule from 'node:module';
import { tmpdir } from 'node:os';
import { dirname, isAbsolute, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

// engineService 在模块顶层 import 了 grpcClient，而 grpcClient 里有
// `import adminProtoText from '.../admin.proto'`——这是 tsup 构建时 `.proto: 'text'`
// loader 的产物（见 tsup.config.ts）。直接用 tsx 跑源码时 Node 不认识 .proto 扩展名，
// 会抛 "Unknown file extension .proto"。这里用 Node 内置的同步 load 钩子把 .proto
// 当文本模块返回，等价于构建时的 loader：不 mock 被测逻辑，也不新增依赖。
//
// 需要 Node >= 22.15（module.registerHooks）；与 test:unit 依赖的 --test glob（Node >= 21）同代。
const hooksApi = nodeModule as unknown as {
  registerHooks?: (options: {
    load?: (
      url: string,
      context: unknown,
      nextLoad: (url: string, context: unknown) => unknown
    ) => unknown;
  }) => unknown;
};

if (typeof hooksApi.registerHooks !== 'function') {
  throw new Error(
    'engine-service.test.ts requires Node.js >= 22.15 (module.registerHooks) to load engineService'
  );
}

hooksApi.registerHooks({
  load(url, context, nextLoad) {
    if (url.endsWith('.proto')) {
      const text = readFileSync(fileURLToPath(url), 'utf8');
      return {
        format: 'module',
        source: `export default ${JSON.stringify(text)};`,
        shortCircuit: true,
      };
    }
    return nextLoad(url, context);
  },
});

// 钩子必须先于模块加载生效，所以这里用 top-level await 动态 import
// （静态 import 会在整个文件执行前被提升，那时钩子还没注册）。
const { resolveConfigPath, resolveNodeIdFromConfig } = await import('../../src/services/engineService');

const HERE = dirname(fileURLToPath(import.meta.url));
// test/unit -> test -> RanScheduler.Cli -> 仓库根（resolveConfigPath 的仓库发现结果必须与之一致）
const REPO_ROOT = resolve(HERE, '..', '..', '..');
const REPO_CONFIG_DIR = join(REPO_ROOT, 'config');

describe('resolveConfigPath', () => {
  let tempDir = '';
  let existingAbsolute = '';

  before(() => {
    // 绝对路径分支需要真实存在的文件；用系统临时目录，避免污染仓库。
    tempDir = mkdtempSync(join(tmpdir(), 'rs-cli-resolve-config-'));
    existingAbsolute = join(tempDir, 'temp-node.yaml');
    writeFileSync(
      existingAbsolute,
      'mode: 0\ncluster:\n  node_address: localhost:5001\n',
      'utf8'
    );
  });

  after(() => {
    // 临时目录必须清理：单元测试不能给机器的 %TEMP% 留垃圾，也不能影响下一次运行。
    rmSync(tempDir, { recursive: true, force: true });
  });

  it('resolves a bare file name inside the repo config directory', () => {
    // 打包版 `rs start memory.yaml` 的常见写法：config/ 下的裸文件名。
    assert.equal(resolveConfigPath('memory.yaml'), join(REPO_CONFIG_DIR, 'memory.yaml'));
  });

  it('resolves a repo-root relative path', () => {
    // `config/memory.yaml` 是文档里最常见的写法；以前会被拼成 config/config/... 而找不到。
    assert.equal(resolveConfigPath('config/memory.yaml'), join(REPO_CONFIG_DIR, 'memory.yaml'));
  });

  it('resolves a nested repo-root relative path', () => {
    assert.equal(resolveConfigPath('config/single.yaml'), join(REPO_CONFIG_DIR, 'single.yaml'));
  });

  it('returns an existing absolute path unchanged', () => {
    // 绝对路径不能再被拼上 config/ 前缀（那是旧实现的 bug）。
    assert.equal(resolveConfigPath(existingAbsolute), existingAbsolute);
    assert.ok(isAbsolute(resolveConfigPath(existingAbsolute)));
  });

  it('throws for a missing absolute path', () => {
    const missing = join(tempDir, 'missing.yaml');
    assert.throws(
      () => resolveConfigPath(missing),
      (err: unknown) => {
        assert.ok(err instanceof Error);
        // 绝对路径不存在时不应再去 config/ 里猜，直接把用户给的原路径报出来。
        assert.equal(err.message, `Config file not found: ${missing}`);
        return true;
      }
    );
  });

  it('throws for a missing relative path and lists the tried candidates', () => {
    // 报错要带上尝试过的路径，否则用户不知道该把配置文件放哪。
    const missing = 'unit-test-missing-config.yaml';
    assert.throws(
      () => resolveConfigPath(missing),
      (err: unknown) => {
        assert.ok(err instanceof Error);
        assert.match(err.message, /Config file not found: tried /);
        assert.ok(err.message.includes(join(REPO_CONFIG_DIR, missing)));
        assert.ok(err.message.includes(join(REPO_ROOT, missing)));
        return true;
      }
    );
  });

  it('throws when the config argument is empty', () => {
    // 空参数是调用方的编程错误：明确提示用法，而不是静默回落到某个默认配置。
    assert.throws(() => resolveConfigPath(''), /Config file is required/);
  });
});

describe('resolveNodeIdFromConfig', () => {
  let tempDir = '';

  before(() => {
    tempDir = mkdtempSync(join(tmpdir(), 'rs-cli-node-id-'));
  });

  after(() => {
    rmSync(tempDir, { recursive: true, force: true });
  });

  function writeConfig(fileName: string, content: string): string {
    const filePath = join(tempDir, fileName);
    writeFileSync(filePath, content, 'utf8');
    return filePath;
  }

  it('uses cluster.node_id instead of the config file name', () => {
    // `rs start --config cluster.yaml`：节点名必须是配置里的 node-01，而不是文件名 cluster；
    // pid/log/--node 的匹配都依赖它。
    const filePath = writeConfig(
      'cluster.yaml',
      'mode: 2\ncluster:\n  node_id: "node-01"\n  node_address: localhost:5001\n'
    );
    assert.equal(resolveNodeIdFromConfig(filePath), 'node-01');
  });

  it('accepts single quotes and a trailing comment', () => {
    const filePath = writeConfig(
      'single-quoted.yaml',
      "mode: 2\ncluster:\n  node_id: 'node_02'  # 注释\n  node_address: localhost:5002\n"
    );
    assert.equal(resolveNodeIdFromConfig(filePath), 'node_02');
  });

  it('falls back to the file name when node_id is absent', () => {
    // memory / single 配置没有 cluster.node_id：沿用文件名（memory → memory）
    const filePath = writeConfig('memory.yaml', 'mode: 0\ncluster:\n  node_address: localhost:5001\n');
    assert.equal(resolveNodeIdFromConfig(filePath), 'memory');
  });

  it('strips .yml as well as .yaml', () => {
    const filePath = writeConfig('custom.yml', 'mode: 1\ncluster:\n  node_address: localhost:5001\n');
    assert.equal(resolveNodeIdFromConfig(filePath), 'custom');
  });

  it('ignores commented-out node_id lines', () => {
    // 示例配置里常见 "# node_id: ..."；注释不能当成真实节点名
    const filePath = writeConfig(
      'commented.yaml',
      'mode: 2\ncluster:\n  # node_id: node-99\n  node_address: localhost:5001\n'
    );
    assert.equal(resolveNodeIdFromConfig(filePath), 'commented');
  });
});
