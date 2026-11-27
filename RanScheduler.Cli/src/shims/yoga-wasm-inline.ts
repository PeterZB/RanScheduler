// ink 4 通过 yoga-wasm-web 的 node 入口用 createRequire(import.meta.url).resolve('./yoga.wasm')
// 读 wasm 文件；pkg 的 snapshot 里这个路径对 CJS resolver 不可见。这里改为构建期把 wasm
// 以 base64 内联，运行时解码后交给 initYoga(bytes)，不再依赖任何外部文件。
// 深层路径用相对 node_modules 的写法，避免 esbuild 的 alias（按包名前缀匹配）把它绕回来。
import initYoga from '../../node_modules/yoga-wasm-web/dist/index.js';
import wasmBase64 from '../../node_modules/yoga-wasm-web/dist/yoga.wasm';

const wasmBytes = Uint8Array.from(Buffer.from(wasmBase64 as unknown as string, 'base64'));
const Yoga = await initYoga(wasmBytes);

export default Yoga;
