// A Shiki theme that approximates the JetBrains dark editor with Rider's C#
// colors. TextMate scopes carry no semantic information, so members that Rider
// tells apart by symbol kind share a color here.
export const editorBackground = '#1e1f22';
export const editorForeground = '#bdbdbd';

const keyword = '#6c95eb';
const string = '#c9a26d';
const number = '#ed94c0';
const comment = '#85c46c';
export const typeColor = '#c191ff';
const method = '#39cc9b';
export const memberColor = '#66c3cc';

export const jetbrainsDarkTheme = {
  name: 'jetbrains-dark',
  type: 'dark',
  colors: {
    'editor.background': editorBackground,
    'editor.foreground': editorForeground,
  },
  tokenColors: [
    {
      scope: ['comment', 'punctuation.definition.comment'],
      settings: { foreground: comment },
    },
    {
      scope: ['keyword', 'storage', 'storage.type', 'storage.modifier', 'constant.language', 'variable.language'],
      settings: { foreground: keyword },
    },
    {
      scope: ['string', 'punctuation.definition.string', 'constant.character'],
      settings: { foreground: string },
    },
    {
      scope: ['constant.numeric'],
      settings: { foreground: number },
    },
    {
      scope: ['entity.name.type', 'entity.name.class', 'entity.name.namespace', 'support.type', 'support.class'],
      settings: { foreground: typeColor },
    },
    {
      scope: ['entity.name.function', 'support.function', 'meta.function-call'],
      settings: { foreground: method },
    },
    {
      scope: ['variable.other.property', 'entity.name.variable.property', 'entity.name.variable.field', 'variable.other.object.property', 'support.type.property-name'],
      settings: { foreground: memberColor },
    },
    {
      scope: ['variable', 'entity.name.variable', 'punctuation', 'keyword.operator'],
      settings: { foreground: editorForeground },
    },
  ],
};
