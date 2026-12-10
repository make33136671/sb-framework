#!/usr/bin/env node
/**
 * 给控制器写**显式** RESTful 路由（替代运行时约定，约定在 MVC 10 里拿不到正确时机）。
 *
 *  类上  [ApiController, ..., Route("[controller]/[action]")]   →  [ApiController, ..., Route("admin/member")]
 *  方法  [HttpGet]                                               →  [HttpGet("list")]
 *
 * 面：类上 Authorize 用 JwtApp → api，其余 → admin；资源名 = 类名去 Controller 后小写。
 * 跳过：控制器/动作已有绝对路由（"/" 或 "~/" 开头）。
 */
const fs = require('fs');

const files = process.argv.slice(2).filter((a) => !a.startsWith('--'));
const dry = process.argv.includes('--dry');

const inferVerb = (name) => {
  const a = name.toLowerCase();
  if (/^(del|remove|kick)/.test(a)) return 'Delete';
  if (/^(add|create|set|update|save|edit|reset|bind|unbind|change|logout)/.test(a)) return 'Post';
  return 'Get';
};

let touched = 0;
for (const file of files) {
  let src = fs.readFileSync(file, 'utf8');
  const cm = src.match(/public\s+(?:partial\s+)?class\s+(\w+)Controller\b/);
  if (!cm) continue;
  const cls = cm[1];
  const declStart = src.lastIndexOf('class ' + cls + 'Controller');
  if (declStart < 0) continue;
  let header = src.slice(0, declStart);

  // 类级绝对路由 → 跳过整个文件
  if (/\[Route\(\s*"\/|\[Route\(\s*"~\//.test(header)) {
    console.log(`${file}: SKIP (absolute class route)`);
    continue;
  }

  const area = /AuthenticationSchemes\s*=\s*[^)]*JwtApp/.test(header) ? 'api' : 'admin';
  const resource = cls.toLowerCase();
  const classRoute = `Route("${area}/${resource}")`;

  const notes = [];

  // ① 类上已有 Route(...) → 替换模板；没有 → 在属性块末尾或 class 前插入
  if (/Route\(\s*"[^"]*"\s*\)/.test(header)) {
    header = header.replace(/Route\(\s*"[^"]*"\s*\)(?![\s\S]*Route\()/, classRoute);
    notes.push(`class ${classRoute}`);
  } else {
    // 找最后一个属性行（以 [ 开头的行，且紧跟 class 前置区域）
    const lines = header.split('\n');
    let lastAttr = -1;
    for (let i = lines.length - 1; i >= 0; i--) {
      if (/^\s*\[/.test(lines[i]) || /^\s*[A-Za-z]+[,)]?\s*$/.test(lines[i])) {
        // 多行属性：[ApiController,\n Authorize(...)]
      }
      if (/\]\s*$/.test(lines[i])) { lastAttr = i; break; }
    }
    if (lastAttr >= 0) {
      const indent = (lines[lastAttr].match(/^\s*/) || [''])[0];
      lines.splice(lastAttr + 1, 0, `${indent}[${classRoute}]`);
      header = lines.join('\n');
      notes.push(`class ${classRoute}`);
    }
  }
  src = header + src.slice(declStart);

  // ② 方法级 [HttpXxx] → 加动作名
  const lines = src.split('\n');
  let inClass = false;
  let bodyDepth = 0;
  let n = 0;
  for (let i = 0; i < lines.length; i++) {
    if (!inClass) {
      if (new RegExp(`class\\s+${cls}Controller\\b`).test(lines[i])) inClass = true;
      continue;
    }
    const vm = lines[i].match(/^(\s*)\[Http(Get|Post|Put|Patch|Delete)(?:\(([^()]*)\))?([^\]]*)\](\s*)$/);
    if (!vm) continue;
    const [, indent, verb, args, rest, tail] = vm;
    if (args && /^\s*"\/|^\s*"~\//.test(args)) continue;      // 动作级绝对路由
    if (args && /"/.test(args)) {                                // 已有具名路由
      continue;
    }
    // 找后面的方法签名
    let j = i + 1;
    while (j < lines.length && !/\b(\w+)\s*\(/.test(lines[j])) j++;
    const sm = (lines[j] || '').match(/\s(\w+)\s*\(/);
    if (!sm) continue;
    const action = sm[1].toLowerCase();
    const extra = args ? `, ${args.trim()}` : '';
    lines[i] = `${indent}[Http${verb}("${action}"${extra})${rest}]${tail}`;
    notes.push(`  ${action} → [Http${verb}("${action}")]`);
    n++;
  }
  src = lines.join('\n');

  if (!dry) fs.writeFileSync(file, src);
  if (notes.length) {
    console.log(`${file}: ${n} action(s)`);
    console.log(notes.join('\n'));
    touched++;
  }
}
console.log(`\n${touched} file(s) touched`);
