#!/usr/bin/env node
/**
 * 把控制器类上的 `Route("[controller]/[action]")` 换成显式的 `Route("admin/<resource>")`
 * （或 /api/<resource>）。同时给没有类级路由的框架控制器补一个。
 */
const fs = require('fs');

const files = process.argv.slice(2).filter((a) => !a.startsWith('--'));
const dry = process.argv.includes('--dry');

const AREA_OVERRIDES = {
  // 用户面控制器：走 /api
  ApiController: 'api',
};

for (const file of files) {
  let src = fs.readFileSync(file, 'utf8');
  const cm = src.match(/public\s+(?:partial\s+)?class\s+(\w+)Controller\b/);
  if (!cm) continue;
  const className = cm[1];
  const declIdx = src.indexOf(`class ${className}Controller`);
  const header = src.slice(0, declIdx);

  // 跳过类级绝对路由
  const absRoute = /\[Route\(\s*"\//.test(header);
  if (absRoute) {
    console.log(`${file}: SKIP absolute`);
    continue;
  }

  const area =
    AREA_OVERRIDES[className] ||
    // 类本身标注 JwtApp → /api
    (/AuthenticationSchemes\s*=\s*[^)]*JwtApp/.test(header) ? 'api' : 'admin');
  const resource = className.toLowerCase();
  const want = `[Route("${area}/${resource}")]`;

  // 情况 A：header 里已有 Route("[controller]/[action]") 形态
  const re = /\[Route\(\s*"\/?(\[controller\]\/\[action\]|[^"\/][^"]*)"\s*\)\]/;
  let changed = false;
  if (re.test(header)) {
    const newHeader = header.replace(re, want);
    src = newHeader + src.slice(declIdx);
    changed = true;
  } else if (!/\[Route\(/.test(header)) {
    // 情况 B：完全没有类级路由 —— 在 class 关键字前插一行
    const at = declIdx;
    const insert = `${want}\n`;
    src = src.slice(0, at) + insert + src.slice(at);
    changed = true;
  }

  if (changed && !dry) fs.writeFileSync(file, src);
  console.log(`${file}: ${changed ? want : 'unchanged'}`);
}
