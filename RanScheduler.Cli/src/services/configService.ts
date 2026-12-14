import * as fs from 'fs';
import * as path from 'path';
import { homedir } from 'os';
import * as yaml from 'js-yaml';
import { fileURLToPath } from 'url';
import { AppConfig } from '../types/config';
import { loadRuntimeEnv } from './runtimeEnv';

loadRuntimeEnv();

function resolveRepoRoot(): string {
  // 1. Try import.meta.url (works for both tsx dev and bundled dist)
  try {
    const __file = fileURLToPath(import.meta.url);
    let dir = path.dirname(__file);
    for (let i = 0; i < 5; i++) {
      if (fs.existsSync(path.join(dir, 'RanScheduler.Console'))) {
        return dir;
      }
      const parent = path.dirname(dir);
      if (parent === dir) break;
      dir = parent;
    }
  } catch { /* import.meta.url may not be available in all contexts */ }

  // 2. Try process.cwd() and its parents (for when run from subdirectories)
  let cwdDir = process.cwd();
  for (let i = 0; i < 3; i++) {
    if (fs.existsSync(path.join(cwdDir, 'RanScheduler.Console'))) {
      return cwdDir;
    }
    const parent = path.dirname(cwdDir);
    if (parent === cwdDir) break;
    cwdDir = parent;
  }

  // 3. Fallback to process.cwd()
  return process.cwd();
}

const CONFIG_DIR = resolveWizardConfigDir();

/**
 * 向导写出的配置必须落在引擎实际读取的目录：
 * - 有 RANSCHEDULER_DATA_DIR：<data>/config（单文件解压版由 rs.cmd 设置）
 * - 打包版未设置：%USERPROFILE%\.ranscheduler\config
 * - 源码运行：仓库/config
 */
function resolveWizardConfigDir(): string {
  // 单文件版没有仓库，必须和 EngineService 使用同一个数据根。
  if ((process as any).pkg) {
    const explicit = process.env.RANSCHEDULER_DATA_DIR?.trim();
    return path.join(explicit || path.join(homedir(), '.ranscheduler'), 'config');
  }

  // 源码运行：EngineService 优先仓库根，向导也写仓库 config/。
  return path.resolve(resolveRepoRoot(), 'config');
}

export class ConfigService {
  static ensureConfigDir(): void {
    if (!fs.existsSync(CONFIG_DIR)) {
      fs.mkdirSync(CONFIG_DIR, { recursive: true });
    }
  }

  static loadConfig(fileName: string): AppConfig {
    const filePath = path.join(CONFIG_DIR, fileName);
    if (!fs.existsSync(filePath)) {
      throw new Error(`Config file not found: ${filePath}`);
    }
    const content = fs.readFileSync(filePath, 'utf8');
    return yaml.load(content) as AppConfig;
  }

  static saveConfig(fileName: string, config: AppConfig): void {
    this.ensureConfigDir();
    const filePath = path.join(CONFIG_DIR, fileName);
    const content = yaml.dump(config, { indent: 2, lineWidth: 120 });
    fs.writeFileSync(filePath, content, 'utf8');
  }

  static listConfigs(): string[] {
    this.ensureConfigDir();
    return fs.readdirSync(CONFIG_DIR)
      .filter(f => f.endsWith('.yaml') || f.endsWith('.yml'))
      .sort();
  }

  static generateClusterConfig(
    nodeCount: number,
    basePort: number,
    dbConnStr: string
  ): AppConfig[] {
    const configs: AppConfig[] = [];
    const nodes: string[] = [];

    for (let i = 1; i <= nodeCount; i++) {
      nodes.push(`localhost:${basePort + i - 1}`);
    }

    for (let i = 1; i <= nodeCount; i++) {
      const config: AppConfig = {
        mode: 2,
        cluster: {
          node_id: `node-0${i}`,
          node_address: `localhost:${basePort + i - 1}`,
          nodes,
          heartbeat_interval: 5,
          election_timeout: 30,
          distribution_strategy: 'LeastTasks',
          dll_storage: {
            type: 'SharedFolder',
            config: {
              path: `./dll-store/node${i}`
            }
          }
        },
        db: {
          log_enabled: false,
          type: 'MySql',
          conn_str: dbConnStr
        },
        job: {
          max_concurrency: 100,
          time_out: 300,
          dead_lock_detection: 600,
          retry: {
            retries: 3,
            delay: 10,
            exponential_backoff: false
          }
        }
      };
      configs.push(config);
    }

    return configs;
  }

  static generateSingleConfig(dbConnStr: string): AppConfig {
    return {
      mode: 1,
      cluster: {
        node_address: 'localhost:5001'
      },
      db: {
        log_enabled: false,
        type: 'MySql',
        conn_str: dbConnStr
      },
      job: {
        max_concurrency: 100,
        time_out: 300,
        dead_lock_detection: 600,
        retry: {
          retries: 3,
          delay: 10,
          exponential_backoff: false
        }
      }
    };
  }

  static generateMemoryConfig(): AppConfig {
    return {
      mode: 0,
      cluster: {
        node_address: 'localhost:5001'
      },
      job: {
        max_concurrency: 100,
        time_out: 300,
        dead_lock_detection: 600,
        retry: {
          retries: 3,
          delay: 10,
          exponential_backoff: false
        }
      }
    };
  }
}
