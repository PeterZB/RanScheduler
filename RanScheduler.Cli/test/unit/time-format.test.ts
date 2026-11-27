import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';

import { formatLocalDateTime } from '../../src/services/timeFormat';

// 期望值一律由 Date 的"本地分量"算出：CI 可能在 UTC，开发机在 +08，
// 硬编码字符串会在两种机器上得出不同结果。这样写只验证"UTC 瞬间 → 本机时区"这一层，
// 同时仍然能证明实现没有把 UTC 墙钟直接当成结果。

function pad2(n: number): string {
  return String(n).padStart(2, '0');
}

function expectedLocal(iso: string): string {
  const d = new Date(iso);
  return (
    `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-${pad2(d.getDate())} ` +
    `${pad2(d.getHours())}:${pad2(d.getMinutes())}:${pad2(d.getSeconds())}`
  );
}

describe('formatLocalDateTime', () => {
  it('renders a dash for an empty value', () => {
    // 没有时间可显示时给 '-'，不能渲染成空字符串污染表格列。
    assert.equal(formatLocalDateTime(''), '-');
    assert.equal(formatLocalDateTime('   '), '-');
  });

  it('renders a dash for null and undefined', () => {
    // 接口数组里缺字段时会是 undefined/null，展示层不能渲染成 'undefined' / 'null'。
    assert.equal(formatLocalDateTime(null), '-');
    assert.equal(formatLocalDateTime(undefined), '-');
  });

  it('keeps the Unknown marker as-is', () => {
    // 引擎没有下次触发时间时可能给 'Unknown'：原样显示，不能尝试当成日期解析。
    assert.equal(formatLocalDateTime('Unknown'), 'Unknown');
    assert.equal(formatLocalDateTime('unknown'), 'unknown');
  });

  it('returns unparseable values unchanged', () => {
    // 旧引擎可能给自定义格式；解析不了就原样返回，至少信息不丢。
    assert.equal(formatLocalDateTime('not-a-date'), 'not-a-date');
  });

  it('converts a UTC timestamp to local time', () => {
    const raw = '2026-11-25T12:34:56Z';
    const actual = formatLocalDateTime(raw);
    assert.equal(actual, expectedLocal(raw));
    // 输出必须是本地墙钟格式，不带时区后缀。
    assert.match(actual, /^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}$/);
  });

  it('converts an offset timestamp to local time', () => {
    const raw = '2026-11-25T20:34:56+08:00';
    assert.equal(formatLocalDateTime(raw), expectedLocal(raw));
  });

  it('renders the same instant identically regardless of offset notation', () => {
    // 12:34:56Z 与 20:34:56+08:00 是同一瞬间，展示结果必须一致；
    // 这条断言不依赖测试机时区，是本文件里最有价值的一条。
    assert.equal(
      formatLocalDateTime('2026-11-25T12:34:56Z'),
      formatLocalDateTime('2026-11-25T20:34:56+08:00')
    );
  });

  it('formats a timezone-less timestamp as the same wall clock', () => {
    // 无时区的 ISO 按 ECMAScript 规则解析为本地时间，输出应与输入墙钟一致。
    assert.equal(formatLocalDateTime('2026-11-25T12:34:56'), '2026-11-25 12:34:56');
  });

  it('pads every component to two digits', () => {
    // 个位数的月/日/时/分/秒必须补零，否则列宽在表格里会跳动。
    assert.equal(formatLocalDateTime('2026-01-02T03:04:05'), '2026-01-02 03:04:05');
  });

  it('trims surrounding whitespace before parsing', () => {
    // 引擎的字符串可能带空白（YAML/日志搬运过程），trim 之后仍应正常转换。
    const actual = formatLocalDateTime('  2026-11-25T12:34:56Z  ');
    assert.equal(actual, expectedLocal('2026-11-25T12:34:56Z'));
  });
});
