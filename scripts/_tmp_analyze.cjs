#!/usr/bin/env node
/**
 * 分析每处 `Result` 出现的「实际返回形态」，帮助人工/批量决定新返回类型。
 *
 * 做法：对每个文件按行扫描，遇到（a）签名里出现 `Result` 的方法声明，
 * 或（b）第一轮机械替换留下的 `Void` 占位，就往下扫描到花括号配平为止，
 * 收集里面所有 `return X;` / `throw ...;` 语句，输出归类：
 *   回 null           → 无返回体（可 void / 或需人工）
 *   回 PagedResult<>  → PagedResult<T>
 *   回 new {...}      → object（匿名结构）
 *   回 单个标识符      → 该标识符（需人工确认是不是 DTO）
 */
const fs = require('fs');
const path = require('path');

const roots = process.argv.slice(2);
const exts = /\.cs$/;
const skip = /[\\/](obj|bin)[\\/]/;

function walk(dir, out = []) {
  for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
    const p = path.join(dir, e.name);
    if (skip.test(p)) continue;
    if (e.isDirectory()) walk(p, out);
    else if (exts.test(p)) out.push(p);
  }
  return out;
}

const files = roots.flatMap((r) => (fs.statSync(r).isDirectory() ? walk(r) : [r]));

function braceDelta(line) {
  let d = 0;
  for (const ch of line) {
    if (ch === '{') d++;
    else if (ch === '}') d--;
  }
  return d;
}

/** 从 startLine(0-based) 往下，收集到方法体结束的所有 return/throw 语句 */
function collectReturns(lines, startLine) {
  const rets = [];
  let i = startLine;
  // 找第一个 '{' 开启方法体
  while (i < lines.length && !lines[i].includes('{')) i++;
  if (i >= lines.length) return rets;
  let depth = 0;
  let started = false;
  for (; i < lines.length; i++) {
    const ln = lines[i];
    if (!started) {
      depth += braceDelta(ln);
      if (depth > 0) started = true;
      continue;
    }
    const m = ln.match(/\breturn\s+(.+?);/);
    if (m) rets.push(m[1].trim().slice(0, 90));
    depth += braceDelta(ln);
    if (depth <= 0) break;
  }
  return rets;
}

const report = [];
for (const f of files) {
  const text = fs.readFileSync(f, 'utf8');
  if (!/\bResult\b|\bVoid\b/.test(text)) continue;
  const lines = text.split('\n');
  lines.forEach((ln, idx) => {
    const isSig = /\b(public|protected|internal)\b[^;{}]*\b(Result|Task<Result>|Task<Result\?>)\b[^;{}]*\(/.test(ln);
    const isVoid = /\bVoid\b/.test(ln);
    if (!isSig && !isVoid) return;
    if (/\/\/\//.test(ln)) return;
    const rets = collectReturns(lines, idx);
    report.push({
      file: f,
      line: idx + 1,
      sig: ln.trim().slice(0, 130),
      returns: rets,
    });
  });
}

for (const r of report) {
  const kinds = [...new Set(r.returns.map((x) => {
    if (x === 'null') return 'null';
    if (/^PagedResult</.test(x)) return 'PagedResult';
    if (/^new\s*(\(\s*\)|\{\s*\})/.test(x)) return 'empty';
    if (/^new\s*\{/.test(x)) return 'anon';
    if (/^new\s+[A-Z]/.test(x)) return 'newType';
    if (/^\(/.test(x)) return 'tuple';
    return 'plain';
  }))].join(',') || 'noReturn';
  console.log(`${kinds}\t${r.file}:${r.line}\t${r.sig}`);
}
console.log(`\n# ${report.length} sites`);
