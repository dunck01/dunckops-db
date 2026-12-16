import ts from 'typescript';
import type { Plugin } from 'vite';
import { english } from '../src/lib/translations';

// Source-key catalog keeps existing copy intact. Only known display literals are localized.
export function localizedCopy(): Plugin {
  return {
    name: 'localized-copy',
    enforce: 'pre',
    transform(code, id) {
      if (!/\/src\/(?:App\.tsx|components\/.*\.tsx|lib\/(?:api|masks)\.ts)$/.test(id.replaceAll('\\', '/')) || id.includes('__tests__')) return;
      const source = ts.createSourceFile(id, code, ts.ScriptTarget.Latest, true, ts.ScriptKind.TSX);
      const edits: { start: number; end: number; value: string }[] = [];
      const known = (text: string) => Object.hasOwn(english, text.replace(/\s+/g, ' ').trim());
      function visit(node: ts.Node) {
        if (ts.isJsxAttribute(node) && node.name.getText(source) === 'href' && node.initializer) {
          const initializer = node.initializer;
          const expression = ts.isJsxExpression(initializer) ? initializer.expression : initializer;
          if (expression) {
            if (ts.isJsxExpression(initializer)) {
              edits.push({ start: expression.getStart(source), end: expression.getStart(source), value: '__href(' });
              edits.push({ start: expression.end, end: expression.end, value: ')' });
            } else {
              edits.push({ start: initializer.getStart(source), end: initializer.end, value: `{__href(${expression.getText(source)})}` });
            }
          }
        }
        if (ts.isBinaryExpression(node) && node.operatorToken.kind === ts.SyntaxKind.EqualsToken && /\blocation\.href$/.test(node.left.getText(source))) {
          edits.push({ start: node.right.getStart(source), end: node.right.getStart(source), value: '__url(' });
          edits.push({ start: node.right.end, end: node.right.end, value: ')' });
        }
        if (ts.isCallExpression(node) && /\.(?:toLocaleDateString|toLocaleTimeString|toLocaleString)$/.test(node.expression.getText(source))) {
          const argument = node.arguments[0];
          if (!argument) edits.push({ start: node.end - 1, end: node.end - 1, value: '__language()' });
          else if (argument.getText(source) === '[]' || (ts.isStringLiteral(argument) && argument.text === 'pt-BR')) edits.push({ start: argument.getStart(source), end: argument.end, value: '__language()' });
        }
        if (ts.isNewExpression(node) && node.expression.getText(source) === 'Intl.NumberFormat' && node.arguments?.[0]) {
          const argument = node.arguments[0];
          if (ts.isStringLiteral(argument) && argument.text === 'pt-BR') edits.push({ start: argument.getStart(source), end: argument.end, value: '__language()' });
        }
        if (ts.isJsxText(node) && known(node.text)) {
          const lines = node.text.split(/\r?\n/);
          const text = lines.map((line, index) => {
            let value = line.replace(/\t/g, ' ');
            if (index > 0) value = value.trimStart();
            if (index < lines.length - 1) value = value.trimEnd();
            return value;
          }).filter(Boolean).join(' ');
          if (text.trim()) edits.push({ start: node.pos, end: node.end, value: `{__t(${JSON.stringify(text)})}` });
        } else if ((ts.isStringLiteral(node) || ts.isNoSubstitutionTemplateLiteral(node)) && known(node.text)) {
          const parent = node.parent;
          if (['a', 'de'].includes(node.text) || (ts.isJsxAttribute(parent) && !['title', 'placeholder', 'alt', 'aria-label'].includes(parent.name.getText(source)))) return;
          if (ts.isLiteralTypeNode(parent) || (ts.isPropertyAssignment(parent) && parent.name === node) || (ts.isBinaryExpression(parent) && [ts.SyntaxKind.EqualsEqualsEqualsToken, ts.SyntaxKind.ExclamationEqualsEqualsToken].includes(parent.operatorToken.kind))) return;
          const value = `__t(${JSON.stringify(node.text)})`;
          edits.push({ start: node.getStart(source), end: node.end, value: ts.isJsxAttribute(parent) ? `{${value}}` : value });
        } else if (ts.isTemplateExpression(node)) {
          const parts = [node.head, ...node.templateSpans.map(span => span.literal)];
          for (const part of parts) {
            if (!known(part.text)) continue;
            const value = ts.isTemplateHead(part) ? '`' + '${__t(' + JSON.stringify(part.text) + ')}${' : ts.isTemplateTail(part) ? '}${__t(' + JSON.stringify(part.text) + ')}`' : '}${__t(' + JSON.stringify(part.text) + ')}${';
            edits.push({ start: part.getStart(source), end: part.end, value });
          }
        }
        ts.forEachChild(node, visit);
      }
      visit(source);
      const usesFetch = /\bfetch\(/.test(code);
      if (!edits.length && !usesFetch) return;
      // Replace inner literals before inserting wrappers at the same start offset.
      for (const edit of edits.sort((a, b) => b.start - a.start || b.end - a.end)) code = code.slice(0, edit.start) + edit.value + code.slice(edit.end);
      return { code: `import { t as __t, localizedUrl as __url, localizedHref as __href, getLanguage as __language${usesFetch ? ', localizedFetch as fetch' : ''} } from '/src/lib/i18n';\n${code}`, map: null };
    },
  };
}
