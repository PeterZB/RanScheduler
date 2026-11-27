/**
 * 引擎/接口给出的时间字符串 → 本地时间字符串。
 *
 * 背景：cron 的下次触发时刻在引擎里是一个瞬间（UTC），展示字符串历史上直接
 * DateTimeOffset.ToString()，于是在 +08 的机器上会看到 "2026/10/31 6:52:10 +00:00"
 * 这种"比本地慢 8 小时"的写法。这里能解析就按本机时区显示，解析不了原样返回
 * （例如 "Unknown"），旧引擎连上来也不会显示成 UTC。
 */
export function formatLocalDateTime(value: unknown): string {
  const raw = String(value ?? '').trim();
  if (!raw || raw.toLowerCase() === 'unknown') {
    return raw || '-';
  }

  const parsed = new Date(raw);
  if (Number.isNaN(parsed.getTime())) {
    return raw;
  }

  const pad = (n: number) => String(n).padStart(2, '0');
  return (
    parsed.getFullYear() +
    '-' + pad(parsed.getMonth() + 1) +
    '-' + pad(parsed.getDate()) +
    ' ' + pad(parsed.getHours()) +
    ':' + pad(parsed.getMinutes()) +
    ':' + pad(parsed.getSeconds())
  );
}
