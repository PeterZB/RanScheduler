import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';

import {
  normalizeSystemMetrics,
  barChart,
} from '../../src/services/systemMetrics';

// 这组用例守着 `rs monitor` System 面板的数据来源。
// 线上字段名是 snake_case（grpcClient 的 proto-loader 配了 keepCase: true）；
// 曾经按 camelCase 读，导致 CPU/内存/Threads/Total Executions 全部 undefined，
// 面板看起来"没有任何数据"。这里把映射与边界都钉死。

describe('normalizeSystemMetrics', () => {
  it('maps the snake_case fields returned by the Admin gRPC service', () => {
    const view = normalizeSystemMetrics({
      cpu_percent: 12.5,
      memory_mb: 245.7,
      memory_percent: 42.3,
      thread_count: 23,
      total_executions: 7,
    });

    assert.deepEqual(view, {
      cpuPercent: 12.5,
      memoryMb: 245.7,
      memoryPercent: 42.3,
      threadCount: 23,
      totalExecutions: 7,
    });
  });

  it('accepts camelCase as a fallback for hand-built objects', () => {
    const view = normalizeSystemMetrics({
      cpuPercent: 3.5,
      memoryMb: 100,
      memoryPercent: 10,
      threadCount: 8,
      totalExecutions: 2,
    });

    assert.equal(view.cpuPercent, 3.5);
    assert.equal(view.memoryMb, 100);
    assert.equal(view.memoryPercent, 10);
    assert.equal(view.threadCount, 8);
    assert.equal(view.totalExecutions, 2);
  });

  it('parses int64 values that proto-loader delivers as strings', () => {
    // proto 的 int64（total_executions）配了 longs: String，线上到达时是 '7' 而不是 7。
    const view = normalizeSystemMetrics({ total_executions: '7' });
    assert.equal(view.totalExecutions, 7);
  });

  it('falls back to zero for missing or null metrics instead of showing undefined', () => {
    const view = normalizeSystemMetrics(null);
    assert.deepEqual(view, {
      cpuPercent: 0,
      memoryMb: 0,
      memoryPercent: 0,
      threadCount: 0,
      totalExecutions: 0,
    });

    const partial = normalizeSystemMetrics({});
    assert.equal(partial.cpuPercent, 0);
    assert.equal(partial.memoryMb, 0);
    assert.equal(partial.threadCount, 0);
  });

  it('clamps percentages into 0..100', () => {
    const high = normalizeSystemMetrics({ cpu_percent: 250, memory_percent: 101 });
    assert.equal(high.cpuPercent, 100);
    assert.equal(high.memoryPercent, 100);

    const negative = normalizeSystemMetrics({ cpu_percent: -5, memory_percent: -1 });
    assert.equal(negative.cpuPercent, 0);
    assert.equal(negative.memoryPercent, 0);
  });

  it('truncates counts and never returns negative values', () => {
    const view = normalizeSystemMetrics({
      memory_mb: -12,
      thread_count: 4.9,
      total_executions: -3,
    });
    assert.equal(view.memoryMb, 0);
    assert.equal(view.threadCount, 4);
    assert.equal(view.totalExecutions, 0);
  });

  it('ignores non-numeric garbage', () => {
    const view = normalizeSystemMetrics({
      cpu_percent: 'not-a-number',
      memory_mb: {},
      thread_count: null,
      total_executions: '',
    });
    assert.equal(view.cpuPercent, 0);
    assert.equal(view.memoryMb, 0);
    assert.equal(view.threadCount, 0);
    assert.equal(view.totalExecutions, 0);
  });
});

describe('barChart', () => {
  it('renders an empty bar at 0 and a full bar at 100', () => {
    assert.equal(barChart(0, 100, 10), '░'.repeat(10));
    assert.equal(barChart(100, 100, 10), '█'.repeat(10));
  });

  it('renders a proportional bar for a middle value', () => {
    assert.equal(barChart(50, 100, 10), '█'.repeat(5) + '░'.repeat(5));
  });

  it('never overflows the requested width', () => {
    // 超范围 / NaN / max=0 都必须收敛到合法宽度，否则界面会错行
    for (const [value, max] of [[1000, 100], [-5, 100], [NaN, 100], [50, 0]] as const) {
      const bar = barChart(value as number, max as number, 30);
      assert.equal(bar.length, 30, `value=${value} max=${max} -> ${bar}`);
      assert.equal(/^[█░]+$/.test(bar), true);
    }
  });
});
