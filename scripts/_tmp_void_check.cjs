#!/usr/bin/env node
/**
 * 分析 `Void` 占位点上下文：向前后各看若干行，判断它原本是
 *   - return Result.Success("文案");        → 无数据，纯成功
 *   - return Result.Success("文案", 数据);   → 有数据，但机械替换时丢了数据（需从 git diff 恢复）
 * 输出可疑点（Void 前面 25 行内没有 `return 标识符;` 的）。
 */
const fs = require('fs');
const path = require('path');
const skip = /[\\/](obj|bin)[\\/]/;
function walk(dir, out = []) {
  for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
    const p = path.join(dir, e.name);
    if (skip.test(p)) continue;
    if (e.isDirectory()) walk(p, out);
    else if (/\.cs$/.test(p)) out.push(p);
  }
  return out;
}
const files = process.argv.slice(2).flatMap((r) => (fs.statSync(r).isDirectory() ? walk(r) : [r]));
let n = 0;
for (const f of files) {
  const lines = fs.readFileSync(f, 'utf8').split('\n');
  lines.forEach((ln, i) => {
    if (!/\breturn Void;|\?\s*Void\b|=\s*Void\b/.test(ln)) return;
    // 往前找最近的 return（不含本条）
    let suspicious = true;
    for (let j = i - 1; j >= Math.max(0, i - 30); j--) {
      if (/\breturn\s+[^;]+;/.test(lines[j])) { suspicious = false; break; }
      // 遇到新的方法签名就停
      if (/\b(public|private|protected|internal)\b[^;]*\(/.test(lines[j]) && j < i - 1) break;
    }
    if (suspicious) {
      n++;
      console.log(`--- ${f}:${i + 1}`);
      console.log('   ' + lines.slice(Math.max(0, i - 4), i + 1).map((x) => x.trim()).join('\n   '));
    }
  });
}
console.log(`\n# suspicious Void sites: ${n}`);
