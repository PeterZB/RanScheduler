export interface ParsedCommand {
  name: string;
  args: string[];
  flags: Record<string, string | boolean>;
  raw: string;
}

/**
 * 解析已经分好词的一段参数（`process.argv` 那一份或子命令之后的片段）。
 *
 * 关键点：**不要再拼回字符串**。操作系统（Windows 的 PowerShell / cmd）传给 Node 的是
 * 已经去掉引号的 argv——`--cron "0/5 * * * * ?"` 到这里是 `['--cron', '0/5 * * * * ?']`，
 * 每一项本身就是一个完整取值。拼回字符串会把这项里的空格重新变成分隔符，
 * 于是引擎收到残缺的 `0/5`。引号保护在 argv 这一层已经生效过了，这里照着数组取即可。
 *
 * @param tokens 参数片段（不含命令名）
 * @returns 位置参数与旗标
 */
export function parseArgv(tokens: string[]): { args: string[]; flags: Record<string, string | boolean> } {
  const args: string[] = [];
  const flags: Record<string, string | boolean> = {};

  for (let i = 0; i < tokens.length; i++) {
    const token = tokens[i];

    if (token.startsWith('--') || (token.startsWith('-') && token.length > 1)) {
      const flagName = token.startsWith('--') ? token.slice(2) : token.slice(1);
      const eqIndex = flagName.indexOf('=');

      if (eqIndex >= 0) {
        flags[flagName.slice(0, eqIndex)] = flagName.slice(eqIndex + 1);
      } else if (i + 1 < tokens.length && !tokens[i + 1].startsWith('-')) {
        flags[flagName] = tokens[i + 1];
        i++;
      } else {
        flags[flagName] = true;
      }
    } else {
      args.push(token);
    }
  }

  return { args, flags };
}

/**
 * 从 `ParsedCommand` 里取配置文件：`--config X` / `-c X` 优先，其次第一个位置参数。
 *
 * `rs start config/single.yaml` 这种位置写法是最自然的命令行习惯（dotnet/npm/docker 都是这样），
 * 以前只认 --config，位置参数被静默忽略——打包版于是回落到默认 memory.yaml，
 * 用户以为启动的是 single.yaml，实际跑的是内存模式。静默回退比报错更难查。
 */
export function resolveConfigFileFromParsed(cmd: ParsedCommand): string | undefined {
  for (const key of ['config', 'c']) {
    const value = cmd.flags[key];
    if (typeof value === 'string' && value.trim()) {
      return value.trim();
    }
  }
  return cmd.args.find((arg) => arg && !arg.startsWith('-'));
}

/** `resolveConfigFileFromParsed` 的 argv 版本：已分词但还没解析成命令表的参数。 */
export function resolveConfigFile(tokens: string[]): string | undefined {
  const { args, flags } = parseArgv(tokens);
  return resolveConfigFileFromParsed({ name: '', args, flags, raw: '' });
}

export function parseCommand(input: string): ParsedCommand {
  const trimmed = input.trim();
  if (!trimmed) {
    return { name: '', args: [], flags: {}, raw: '' };
  }

  // 词法：引号内的空格不属于分隔符。
  //
  // 以前是逐字符扫描、遇到空格就断词，引号只被"吞掉"而没有起到保护作用，于是
  // `--cron "0/5 * * * * ?"` 会被切成 `--cron` + `0/5`——引擎收到的是残缺的 cron，
  // 报 "Unexpected end of expression"。一次性命令与 REPL 都走这里，两边一起坏。
  const tokens: string[] = [];
  const tokenPattern = /"([^"]*)"|'([^']*)'|(\S+)/g;
  let match: RegExpExecArray | null;

  while ((match = tokenPattern.exec(trimmed)) !== null) {
    tokens.push(match[1] ?? match[2] ?? match[3]);
  }

  const name = tokens[0] || '';
  const args: string[] = [];
  const flags: Record<string, string | boolean> = {};

  for (let i = 1; i < tokens.length; i++) {
    const token = tokens[i];
    if (token.startsWith('--')) {
      const flagBody = token.slice(2);
      const eqIndex = flagBody.indexOf('=');
      if (eqIndex >= 0) {
        flags[flagBody.slice(0, eqIndex)] = flagBody.slice(eqIndex + 1);
      } else if (i + 1 < tokens.length && !tokens[i + 1].startsWith('-')) {
        flags[flagBody] = tokens[i + 1];
        i++;
      } else {
        flags[flagBody] = true;
      }
    } else if (token.startsWith('-') && token.length > 1) {
      const flagName = token.slice(1);
      if (i + 1 < tokens.length && !tokens[i + 1].startsWith('-')) {
        flags[flagName] = tokens[i + 1];
        i++;
      } else {
        flags[flagName] = true;
      }
    } else {
      args.push(token);
    }
  }

  return { name, args, flags, raw: trimmed };
}
