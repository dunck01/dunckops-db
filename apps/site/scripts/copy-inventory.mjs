import ts from 'typescript';
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';

function files(dir) {
  return readdirSync(dir, { withFileTypes: true }).flatMap(entry => entry.isDirectory() ? (entry.name === '__tests__' || entry.name === 'test' ? [] : files(join(dir, entry.name))) : /\.tsx?$/.test(entry.name) ? [join(dir, entry.name)] : []);
}
const values = new Set();
const catalog = ts.createSourceFile('catalog.ts', readFileSync('src/lib/translations.ts', 'utf8'), ts.ScriptTarget.Latest, true);
const translated = new Set();
function keys(node) {
  if (ts.isPropertyAssignment(node) && ts.isStringLiteral(node.name)) translated.add(node.name.text);
  ts.forEachChild(node, keys);
}
keys(catalog);
for (const file of files('src').filter(file => !/lib[\\/]i18n|lib[\\/]translations/.test(file))) {
  const source = ts.createSourceFile(file, readFileSync(file, 'utf8'), ts.ScriptTarget.Latest, true, file.endsWith('tsx') ? ts.ScriptKind.TSX : ts.ScriptKind.TS);
  function visit(node) {
    if (ts.isJsxText(node) || ts.isStringLiteral(node) || ts.isNoSubstitutionTemplateLiteral(node) || ts.isTemplateHead(node) || ts.isTemplateMiddle(node) || ts.isTemplateTail(node)) {
      const text = node.text.replace(/\s+/g, ' ').trim();
      if (text && !translated.has(text) && !/^(?:https?:|\/|#|[a-z]+[-:]|w-|text-|flex|bg-|rounded|absolute|relative|fixed|border|grid|inline|mt-|mb-|mx-|p-|px-|py-|h-|space-|pointer-|min-|max-|block|hidden|font-|group|transition|glass-|prose|items-|justify-|sm:|md:|lg:)/.test(text)) values.add(text);
    }
    ts.forEachChild(node, visit);
  }
  visit(source);
}
console.log(JSON.stringify([...values], null, 2));
