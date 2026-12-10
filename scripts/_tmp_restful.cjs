#!/usr/bin/env node
/**
 * 把控制器里已收敛的 action 整理成 RESTful 语义（docs/API_REDESIGN_PLAN.md §1）：
 *
 *   Del / Delete / Remove  →  [HttpDelete] + [FromQuery] int id   （或保持 [FromForm]→[FromQuery]）
 *   Add / Create           →  [HttpPost] + 返回新资源（不强制 201）
 *   Edit / Update / Save / Set → [HttpPost]（业务上就是「动作」，REST 严格意义的 PUT/PATCH 由
 *                               request DTO 整体替换实现，不额外拆接口）
 *
 * 本脚本只做「[FromForm] 简单参数 → [FromQuery]」与「删除类动词」两类安全替换，
 * 其余保持原样，避免过度自动化。用法：
 *   node scripts/_tmp_restful.cjs <file.cs> [--dry]
 */
const fs = require('fs');

const file = process.argv[2];
const dry = process.argv.includes('--dry');
let text = fs.readFileSync(file, 'utf8');
const orig = text;
const notes = [];

// [FromForm] int id → [FromQuery] int id（仅简单标量，避开 IFormFile 与 DTO）
text = text.replace(/\[FromForm\]\s*(int|long|string|bool)\s+(\w+)/g, (m, type, name) => {
  return `[FromQuery] ${type} ${name}`;
});

// 删除类 action：若方法名以 Del/Delete/Remove 开头且是 [HttpPost]，改成 [HttpDelete]
text = text.replace(/\[HttpPost([^\]]*)\]\s*(?:\[AllowMultipart[^\]]*\]\s*)?\n(\s*)(public\s+(?:async\s+)?[^\s]+\s+(?:Del|Delete|Remove)\w*\s*\()/g,
  (m, postArgs, indent, sig) => {
    notes.push(`Del→DELETE: ${sig.trim()}`);
    return `[HttpDelete${postArgs}]\n${indent}${sig}`;
  });

if (text !== orig) {
  if (!dry) fs.writeFileSync(file, text);
  console.log(`${file}: ${dry ? 'would change' : 'changed'}`);
  notes.forEach((n) => console.log('   ' + n));
} else {
  console.log(`${file}: no change`);
}
