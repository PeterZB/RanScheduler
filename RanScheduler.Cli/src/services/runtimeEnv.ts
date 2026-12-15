import * as fs from 'fs';
import * as path from 'path';

const ENV_FILE_NAME = 'rs.env';
const PATH_KEYS = new Set([
  'RANSCHEDULER_DATA_DIR',
  'RANSCHEDULER_PYTHON',
  'RANSCHEDULER_JAVA',
  'TEMP',
  'TMP',
  'TMPDIR',
]);

let loaded = false;

function findEnvFile(): string | null {
  const exeDir = path.dirname(process.execPath);
  const candidates: string[] = [];

  // 打包版优先读 exe 同目录；双击和从任意目录运行都成立。
  if ((process as any).pkg) {
    candidates.push(path.join(exeDir, ENV_FILE_NAME));
  }

  candidates.push(path.join(process.cwd(), ENV_FILE_NAME));
  candidates.push(path.join(exeDir, ENV_FILE_NAME));

  for (const candidate of candidates) {
    if (fs.existsSync(candidate)) {
      return candidate;
    }
  }

  return null;
}

function stripQuotes(value: string): string {
  if (value.length >= 2) {
    const first = value[0];
    const last = value[value.length - 1];
    if ((first === '"' && last === '"') || (first === "'" && last === "'")) {
      return value.slice(1, -1);
    }
  }
  return value;
}

function expandBaseDir(value: string, baseDir: string): string {
  return value
    .replace(/\$\{EXE_DIR\}/gi, baseDir)
    .replace(/\$EXE_DIR\b/gi, baseDir)
    .replace(/%EXE_DIR%/gi, baseDir);
}

/**
 * 读取 rs.exe 同目录的 rs.env。文件格式为 KEY=VALUE：
 *   RANSCHEDULER_DATA_DIR=.\data
 *   TEMP=.\data\tmp
 *   TMP=.\data\tmp
 *
 * 相对路径按 rs.env 所在目录解析。TEMP/TMP 会提前创建，避免 pkg 在
 * 受限目录里写临时 proto 文件失败。
 */
export function loadRuntimeEnv(): void {
  if (loaded) {
    return;
  }
  loaded = true;

  const envFile = findEnvFile();
  if (!envFile) {
    return;
  }

  let text: string;
  try {
    text = fs.readFileSync(envFile, 'utf8').replace(/^\uFEFF/, '');
  } catch {
    return;
  }

  const baseDir = path.dirname(envFile);
  for (const rawLine of text.split(/\r?\n/)) {
    const line = rawLine.trim();
    if (!line || line.startsWith('#')) {
      continue;
    }

    const separator = line.indexOf('=');
    if (separator <= 0) {
      continue;
    }

    const key = line.slice(0, separator).trim();
    if (!/^[A-Za-z_][A-Za-z0-9_]*$/.test(key)) {
      continue;
    }

    let value = stripQuotes(line.slice(separator + 1).trim());
    value = expandBaseDir(value, baseDir);
    if (PATH_KEYS.has(key) && value && !path.isAbsolute(value)) {
      value = path.resolve(baseDir, value);
    }

    process.env[key] = value;
  }

  // TEMP/TMP/TMPDIR 指向不存在的目录时，临时文件写入会失败。
  for (const key of ['TEMP', 'TMP', 'TMPDIR']) {
    const value = process.env[key];
    if (!value) {
      continue;
    }
    try {
      fs.mkdirSync(value, { recursive: true });
    } catch {
      // 目录不可用时让上层报出真实错误，不吞掉启动流程
    }
  }
}
