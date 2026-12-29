// The language server speaks LSP: positions count from 0, and a range has a start and an end.
// Monaco counts from 1 and has four flat numbers. Every conversion is here, so that no provider
// passes an LSP value to Monaco by accident. No monaco-editor import, so node can test it.
export interface LspPosition { line: number; character: number }
export interface LspRange { start: LspPosition; end: LspPosition }
export interface LspLocation { uri: string; range: LspRange }
export type LspMarkup = string | { kind: string; value: string };

export interface LspCompletionItem {
  label: string;
  kind?: number;
  detail?: string;
  documentation?: LspMarkup | null;
  insertTextFormat?: number;
  textEdit?: { range: LspRange; newText: string };
}

export interface MonacoRange { startLineNumber: number; startColumn: number; endLineNumber: number; endColumn: number }

export function toMonacoRange(range: LspRange): MonacoRange {
  return {
    startLineNumber: range.start.line + 1,
    startColumn: range.start.character + 1,
    endLineNumber: range.end.line + 1,
    endColumn: range.end.character + 1,
  };
}

export function toMarkdown(contents: LspMarkup | null | undefined): { value: string } | undefined {
  if (!contents) return undefined;
  return { value: typeof contents === 'string' ? contents : contents.value };
}

/** A definition result is one location, a list of locations, or null. */
export function toLocations(result: LspLocation | readonly LspLocation[] | null | undefined): LspLocation[] {
  if (!result) return [];
  return 'uri' in result ? [result] : [...result];
}

const SNIPPET_FORMAT = 2;

export function toCompletionText(item: LspCompletionItem, wordRange: MonacoRange): { insertText: string; range: MonacoRange; isSnippet: boolean } {
  return {
    insertText: item.textEdit?.newText ?? item.label,
    range: item.textEdit ? toMonacoRange(item.textEdit.range) : wordRange,
    isSnippet: item.insertTextFormat === SNIPPET_FORMAT,
  };
}
