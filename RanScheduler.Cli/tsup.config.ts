import { defineConfig } from 'tsup';
import { copyFileSync, mkdirSync, readFileSync, existsSync } from 'fs';
import { resolve, dirname } from 'path';
import { fileURLToPath } from 'url';
import { createHash } from 'crypto';

// Admin gRPC 的 proto 只有一份：引擎仓库里的 RanScheduler.Core/Proto/admin.proto（引擎在那里生成
// 服务端，Starter 从它抄一份）。以前 CLI 目录里放着一份手抄的副本，已经和引擎漂移过——引擎加了
// RPC，CLI 这边没有。现在构建时把引擎那份复制进 dist，CLI 运行时只读 dist 里的这一份：
// 契约永远跟引擎一致，dist/cli.js + admin.proto 两个文件也能单独拷走使用。
const here = dirname(fileURLToPath(import.meta.url));
const engineProtoPath = resolve(here, '../RanScheduler.Core/Proto/admin.proto');
const bundledProtoPath = resolve(here, 'dist/admin.proto');


/** 把引擎的 proto 复制到 dist，内容没变时不重写（避免无意义的文件修改时间抖动）。 */
function syncAdminProto(): void {
  const content = readFileSync(engineProtoPath, 'utf8');
  const digest = createHash('sha256').update(content).digest('hex');

  mkdirSync(dirname(bundledProtoPath), { recursive: true });

  if (existsSync(bundledProtoPath)) {
    const existing = createHash('sha256').update(readFileSync(bundledProtoPath)).digest('hex');
    if (existing === digest) {
      return;
    }
  }

  copyFileSync(engineProtoPath, bundledProtoPath);
}

export default defineConfig({
  entry: ['src/cli.tsx'],
  format: ['esm'],
  target: 'node18',
  outDir: 'dist',
  clean: true,
  bundle: true,
  // 依赖全部内联，让 dist/cli.js 只依赖 Node 内置模块；CJS 包里的动态 require 由 banner
  // 注入的 createRequire 兜住（esbuild 的 __require 会优先使用全局 require）。
  noExternal: [/.*/],
  banner: {
    js: "import { createRequire } from 'module'; const require = createRequire(import.meta.url);",
  },
  splitting: false,
  sourcemap: false,
  minify: false,
  esbuildOptions(options) {
    options.jsx = 'transform';
    options.jsxFactory = 'React.createElement';
    options.jsxFragment = 'React.Fragment';
    options.loader = {
      ...(options.loader ?? {}),
      '.wasm': 'base64',
      // proto 文本内联进 bundle：pkg 快照里没有 dist/admin.proto，双击 exe 会找不到契约
      '.proto': 'text',
    };
    options.alias = {
      ...(options.alias ?? {}),
      'react-devtools-core': resolve(here, 'src/shims/react-devtools-core.ts'),
      'yoga-wasm-web': resolve(here, 'src/shims/yoga-wasm-inline.ts'),
      'yoga-wasm-web/auto': resolve(here, 'src/shims/yoga-wasm-inline.ts'),
    };
  },
  // clean 会把 dist 清掉，所以复制必须放在构建之后
  onSuccess: async () => {
    syncAdminProto();
    console.log(`CLI Copied admin.proto -> ${bundledProtoPath}`);
  },
});
