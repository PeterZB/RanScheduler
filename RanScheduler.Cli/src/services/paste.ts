const BRACKETED_PASTE_START = '\x1b[200~';
const BRACKETED_PASTE_END = '\x1b[201~';

/**
 * 清理终端粘贴内容。
 *
 * 终端一次会把整段文本交给 Ink（Windows Terminal 还可能带 bracketed-paste 标记
 * `\x1b[200~` / `\x1b[201~`）。调用方按"单字符按键"处理时，长文本会被整段丢掉——
 * 这就是"rs 里粘贴没反应"。这里去掉标记与控制字符，返回可直接插入的文本。
 */
export function sanitizePastedText(raw: string): string {
  if (!raw) {
    return '';
  }

  return raw
    .split(BRACKETED_PASTE_START)
    .join('')
    .split(BRACKETED_PASTE_END)
    .join('')
    .replace(/[\x00-\x1f\x7f]/g, '');
}
