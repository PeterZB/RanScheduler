import { formatLocalDateTime } from './timeFormat';

export interface TaskListJob {
  id: string;
  type: string;
  name: string;
  status: string;
  nextTrigger: string;
  retry: number;
}

function clip(value: string, width: number): string {
  if (value.length <= width) return value.padEnd(width);
  if (width <= 1) return value.slice(0, width);
  return `${value.slice(0, width - 1)}…`;
}

/**
 * `rs task list` 的表格渲染。
 *
 * 旧实现用固定宽度 + join('')：80 列 Windows 终端里 Type 和 Name 会粘连，
 * Next trigger 会被 Ink 折行。这里按真实终端宽度选布局，窄终端退化成多行卡片。
 */
export function formatTaskList(
  jobs: TaskListJob[],
  columns: number = process.stdout.columns || 100
): string {
  const width = Math.max(60, columns || 100);
  const lines: string[] = [];

  if (width < 120) {
    for (const job of jobs) {
      lines.push(`${job.id}  ${job.type}  [${job.status}]`);
      lines.push(`  Name:  ${job.name}`);
      lines.push(`  Next:  ${formatLocalDateTime(job.nextTrigger)}`);
      lines.push(`  Retry: ${job.retry}`);
      lines.push('');
    }
  } else {
    const idWidth = 17;
    const typeWidth = 13;
    const statusWidth = 9;
    const nextWidth = 19;
    const retryWidth = 5;
    const spaces = 6;
    const nameWidth = Math.max(
      12,
      Math.min(36, width - idWidth - typeWidth - statusWidth - nextWidth - retryWidth - spaces)
    );

    const row = (
      id: string,
      type: string,
      name: string,
      status: string,
      next: string,
      retry: string
    ) => [
      clip(id, idWidth),
      clip(type, typeWidth),
      clip(name, nameWidth),
      clip(status, statusWidth),
      clip(next, nextWidth),
      clip(retry, retryWidth),
    ].join(' ');

    lines.push(row('ID', 'Type', 'Name', 'Status', 'Next trigger', 'Retry'));
    lines.push('─'.repeat(Math.min(width - 1, idWidth + typeWidth + nameWidth + statusWidth + nextWidth + retryWidth + spaces)));
    for (const job of jobs) {
      lines.push(row(
        job.id,
        job.type,
        job.name,
        job.status,
        formatLocalDateTime(job.nextTrigger),
        String(job.retry)
      ));
    }
  }

  lines.push('');
  return lines.join('\n');
}
