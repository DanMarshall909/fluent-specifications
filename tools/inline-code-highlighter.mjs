// Highlights inline C# in prose with the same theme as the code blocks.
//
// A TextMate grammar sees a bare identifier such as `Spec<T>` as a variable, so
// this adds what it can know without a compiler: type names declared in this
// repository's public API, a few platform types, and the interface naming convention.
import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { createHighlighter } from 'shiki';
import {
  editorForeground,
  jetbrainsDarkTheme,
  memberColor,
  typeColor,
} from './jetbrains-dark-theme.mjs';

export const inlineCodeClass = 'inline-code';
export const inlineCodeLanguage = 'csharp';

const root = process.cwd();
const platformTypes = [
  'DbContext', 'DbSet', 'Dictionary', 'Exception', 'Func', 'JsonElement',
  'JsonException', 'JsonSerializerOptions', 'List', 'Queue', 'String',
  'ArgumentException', 'InvalidOperationException', 'InvocationExpression',
];
const keywords = new Set([
  'bool', 'decimal', 'false', 'if', 'int', 'internal', 'null', 'object', 'out',
  'params', 'partial', 'public', 'readonly', 'ref', 'static', 'string', 'true',
  'var',
]);
const declaration = /\bpublic\s+(?:\w+\s+)*?(?:class|record\s+struct|record|struct|interface|enum)\s+([A-Z]\w*)/g;
const identifier = /[A-Za-z_]\w*/g;

function declaredTypes() {
  const files = execFileSync('git', ['ls-files', 'src/*.cs', 'examples/*.cs'], {
    cwd: root,
    encoding: 'utf8',
  }).split(/\r?\n/).filter(Boolean);

  return files.flatMap((file) =>
    [...readFileSync(join(root, file), 'utf8').matchAll(declaration)].map((match) => match[1]));
}

const knownTypes = new Set([...platformTypes, ...declaredTypes()]);
const highlighter = await createHighlighter({
  themes: [jetbrainsDarkTheme],
  langs: [inlineCodeLanguage],
});

/** Says whether inline code is C#, as opposed to a command, path, or rule ID. */
export function looksLikeCSharp(text) {
  if (/^(dotnet|npm|git|bash)\s/.test(text)) return false;
  if (/^[-$@/]/.test(text) || /^\.[^A-Z]/.test(text) || text.includes('/')) return false;
  if (/[a-z0-9]-[a-z0-9]/i.test(text)) return false;
  if (/\.(md|sh|ps1|json|cs|csproj|mjs|html|yml|slnx|props)$/.test(text)) return false;
  if (/^net\d/.test(text)) return false;
  if (/^[a-z0-9_.\s[\]]+$/.test(text)) {
    return text.split(/[\s[\]]+/).filter(Boolean).every((word) => keywords.has(word));
  }

  return /[A-Za-z_]/.test(text);
}

function colorFor(name, next, previous) {
  const isTypeArgument = previous === '<' && /^[A-Z]/.test(name);
  if (knownTypes.has(name) || /^I[A-Z][a-z]/.test(name) || next === '<' || isTypeArgument) return typeColor;
  if (/^[A-Z]/.test(name) && next !== '(') return memberColor;
  return undefined;
}

function refine(token) {
  if (token.color?.toLowerCase() !== editorForeground) return [token];

  const parts = [];
  let cursor = 0;
  for (const match of token.content.matchAll(identifier)) {
    const next = token.content[match.index + match[0].length];
    const previous = token.content[match.index - 1];
    const color = colorFor(match[0], next, previous);
    if (!color) continue;

    if (match.index > cursor) {
      parts.push({ content: token.content.slice(cursor, match.index), color: token.color });
    }
    parts.push({ content: match[0], color });
    cursor = match.index + match[0].length;
  }
  if (cursor < token.content.length) {
    parts.push({ content: token.content.slice(cursor), color: token.color });
  }

  return parts;
}

/** Returns colored text runs for one piece of inline C#. */
export function highlightInline(code) {
  return highlighter
    .codeToTokensBase(code, { lang: inlineCodeLanguage, theme: jetbrainsDarkTheme.name })
    .flat()
    .flatMap(refine);
}

function toSpan({ content, color }) {
  return {
    type: 'element',
    tagName: 'span',
    properties: { style: `color:${color}` },
    children: [{ type: 'text', value: content }],
  };
}

/**
 * A Sätteri hast plugin that highlights inline C# in Markdown. A fenced block's
 * code ends with a line break or is already highlighted, so it is left alone.
 */
export function inlineCodePlugin() {
  return {
    name: 'fluent-specifications:inline-code',
    element: {
      filter: ['code'],
      visit(node) {
        const [only] = node.children ?? [];
        const isPlainInline = node.children?.length === 1
          && only.type === 'text'
          && !only.value.includes('\n');
        if (!isPlainInline || !looksLikeCSharp(only.value)) return;

        return {
          ...node,
          properties: { ...node.properties, className: [inlineCodeClass] },
          children: highlightInline(only.value).map(toSpan),
        };
      },
    },
  };
}
