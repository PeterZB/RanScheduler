import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';

import { sanitizePastedText } from '../../src/services/paste';

// 这些断言守住"在 rs 里粘贴能用"这件事：终端一次交给 Ink 的是一整段文本，
// 调用方按单字符按键处理会把长文本整段丢掉。这里负责把文本变成"可直接插入"的样子。

const PASTE_START = '\x1b[200~';
const PASTE_END = '\x1b[201~';

describe('sanitizePastedText', () => {
  it('strips bracketed paste markers', () => {
    assert.equal(sanitizePastedText(PASTE_START + 'rs start' + PASTE_END), 'rs start');
  });

  it('strips empty bracketed paste markers', () => {
    // 只有标记没有正文时不能留下不可见控制序列。
    assert.equal(sanitizePastedText(PASTE_START + PASTE_END), '');
  });

  it('strips multiple bracketed paste markers', () => {
    const raw = PASTE_START + 'rs ' + PASTE_END + PASTE_START + 'status' + PASTE_END;
    assert.equal(sanitizePastedText(raw), 'rs status');
  });

  it('removes carriage returns and newlines from multi-line pastes', () => {
    // 终端里的换行不是一个可插入字符；保留会把命令提前提交掉，所以直接去掉。
    assert.equal(sanitizePastedText('rs start\r\nrs status'), 'rs startrs status');
    assert.equal(sanitizePastedText('a\rb\nc'), 'abc');
  });

  it('removes tab characters', () => {
    assert.equal(sanitizePastedText('start\t--all'), 'start--all');
  });

  it('removes control characters and DEL', () => {
    // \x00-\x1f 覆盖 ESC、NUL 等；\x7f 是 DEL。它们插进输入框会打乱终端渲染。
    assert.equal(sanitizePastedText('a\x00b\x01c\x1fd\x7fe'), 'abcde');
  });

  it('strips a bare ESC byte but keeps the printable remainder', () => {
    // 失焦/颜色序列里混进来的单独 ESC 要清掉，后面的可见字符（含 '['）保留。
    assert.equal(sanitizePastedText('\x1b[31mred'), '[31mred');
  });

  it('keeps normal text untouched', () => {
    assert.equal(sanitizePastedText('rs status --all'), 'rs status --all');
    // cron 里的空格、斜杠、问号都是普通字符，粘贴后必须原样保留。
    assert.equal(sanitizePastedText('--cron 0/5 * * * * ?'), '--cron 0/5 * * * * ?');
    // 中文输入不能被破坏。
    assert.equal(sanitizePastedText('rs status 中文'), 'rs status 中文');
  });

  it('returns an empty string for an empty input', () => {
    assert.equal(sanitizePastedText(''), '');
  });
});
