/**
 * 一次性命令的统一退出码：成功 0，失败 1。
 *
 * Ink 的 useApp().exit() 默认不会把 CommandResult 的状态带出去；以前
 * `rs task add` 缺参数也以 0 退出，PowerShell/CI 无法判断失败。
 * 在 exit() 之前设置 process.exitCode，Ink 退出后由 Node 继承。
 */
export function exitWithCommandStatus(
  exit: (error?: Error) => void,
  status: 'success' | 'error' | 'info' | 'warning'
): void {
  process.exitCode = status === 'error' ? 1 : 0;
  exit();
}
