import assert from 'node:assert/strict';

/**
 * Ink 会把 ANSI 控制序列（颜色、光标移动、清行）直接写进 stdout。
 * 断言前统一剥掉，只比较人眼能看到的文字。
 */
const ANSI_PATTERN = /\x1b\[[0-9;?]*[A-Za-z]/g;

export function stripAnsi(text: string): string {
  return text.replace(ANSI_PATTERN, '');
}

/** 断言输出里包含某段文字；失败时把完整输出打出来，避免只看到 "false == true"。 */
export function expectContains(output: string, needle: string): void {
  assert.ok(
    output.includes(needle),
    `期望输出包含：${JSON.stringify(needle)}\n--- 实际输出 ---\n${output}`
  );
}

/** 断言输出里**不**包含某段文字（例如回归时不出现 undefined / Job 0）。 */
export function expectNotContains(output: string, needle: string): void {
  assert.ok(
    !output.includes(needle),
    `期望输出不包含：${JSON.stringify(needle)}\n--- 实际输出 ---\n${output}`
  );
}
