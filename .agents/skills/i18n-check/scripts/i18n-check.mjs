#!/usr/bin/env node
// Finds user-facing text without both pt-BR and en (Linux and Windows).
//   web: t('literal') keys missing from apps/web/src/lib/messages.ts (English UI would show the Portuguese source)
//   api: exceptions thrown with a hard-coded Portuguese message instead of LocalizedText.Select(pt, en)
// Usage: node i18n-check.mjs [--changed] [--limit N]
//   --changed  only files changed or untracked in git (use before a commit); default scans everything
import { execFileSync } from 'node:child_process';
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join, relative, sep } from 'node:path';

const root = join(import.meta.dirname, '..', '..', '..', '..');
const args = process.argv.slice(2);
const changedOnly = args.includes('--changed');
const limit = Number(args[args.indexOf('--limit') + 1]) || (args.includes('--limit') ? 0 : 200);
const rel = p => relative(root, p).split(sep).join('/');

function walk(dir, exts, out = []) {
  for (const name of readdirSync(dir)) {
    if (['node_modules', 'bin', 'obj', 'dist', 'Migrations'].includes(name) || name.endsWith('.Tests')) continue;
    const p = join(dir, name);
    if (statSync(p).isDirectory()) walk(p, exts, out);
    else if (exts.some(e => name.endsWith(e))) out.push(p);
  }
  return out;
}

let changed = null;
if (changedOnly) {
  const git = a => execFileSync('git', a, { cwd: root, encoding: 'utf8' }).split('\n').filter(Boolean);
  changed = new Set([...git(['diff', '--name-only', 'HEAD']), ...git(['ls-files', '--others', '--exclude-standard'])]);
}
const scope = files => changed ? files.filter(f => changed.has(rel(f))) : files;
const lineOf = (text, index) => text.slice(0, index).split('\n').length;
const unescape = s => { try { return JSON.parse(`"${s.replace(/\\'/g, "'").replace(/\n/g, '\\n')}"`); } catch { return s; } };

// Catalogue keys: `'source': 'translation',` or double-quoted lines of both maps (English keys of portugueseMessages count too).
const catalogue = readFileSync(join(root, 'apps/web/src/lib/messages.ts'), 'utf8');
const known = new Set([...catalogue.matchAll(/^\s*(['"])((?:\\.|(?!\1)[^\\])*)\1\s*:/gm)].map(m => unescape(m[2])));

const findings = [];
for (const file of scope(walk(join(root, 'apps/web/src'), ['.ts', '.tsx']))) {
  if (file.endsWith(join('lib', 'messages.ts'))) continue;
  const text = readFileSync(file, 'utf8');
  for (const m of text.matchAll(/\bt\(\s*(['"])((?:\\.|(?!\1)[^\\\n])*)\1/g)) {
    const key = unescape(m[2]);
    if (!known.has(key)) findings.push(`web  ${rel(file)}:${lineOf(text, m.index)}  t() key missing in messages.ts: ${JSON.stringify(key)}`);
  }
}

// Portuguese-looking literal passed straight to an exception: accents or common Portuguese words.
const portuguese = /[ãõçáéíóúâêôà]|\b(não|nao|banco|deve|inválid|invalid[oa]|encontrad|permiss|vazia|retornou)/i;
// Codes and texts already translated at the API boundary are not findings.
const boundary = readFileSync(join(root, 'apps/api-dotnet/DunckOps.Api/Helpers/ErrorLocalization.cs'), 'utf8');
const boundaryCodes = new Set([...boundary.matchAll(/"([a-z_]+(?:\.[a-z0-9_]+)+)"\s*(?:=>|or\b)/g)].map(m => m[1]));
const boundaryTexts = new Set([...boundary.matchAll(/^\s*"([^"]+)"\s*=>/gm)].map(m => m[1]));
const translated = (code, text) => boundaryTexts.has(text) ||
  !!code && boundaryCodes.has(code);
for (const file of scope(walk(join(root, 'apps/api-dotnet'), ['.cs']))) {
  const text = readFileSync(file, 'utf8');
  for (const m of text.matchAll(/new\s+(\w*Exception)\(\s*\$?"((?:[^"\\]|\\.)*)"(?:\s*,\s*"([\w.]+)")?/g)) {
    if (portuguese.test(m[2]) && !translated(m[3], m[2])) findings.push(`api  ${rel(file)}:${lineOf(text, m.index)}  ${m[1]} with fixed text (use LocalizedText.Select): ${JSON.stringify(m[2].slice(0, 90))}`);
  }
}

findings.slice(0, limit || findings.length).forEach(f => console.log(f));
if (limit && findings.length > limit) console.log(`... ${findings.length - limit} more (use --limit 0 for all)`);
console.log(`${findings.length} finding(s)${changedOnly ? ' in changed files' : ''}.`);
process.exitCode = findings.length ? 1 : 0;
