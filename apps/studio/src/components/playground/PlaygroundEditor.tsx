'use client';

// A plain Monaco instance for the playground — no LSP. Modeller.Api exposes
// bounded analyze and completion endpoints (see
// docs/architecture/decisions/hosted-workspace-api.mdx). One model per document is kept
// alive for the whole session (not lazily per open tab, unlike local Studio's
// MonacoEditor) so diagnostics can be attached to any file regardless of
// which tab is currently active.
import { useEffect, useRef, useState } from 'react';
import * as monaco from 'monaco-editor';
import '@/lib/monaco-worker';
import { MODELLER_EDITOR_OPTIONS, registerModellerLanguages, languageIdForPath } from '@/lib/monaco-languages';
import { watchMonacoTheme } from '@/lib/monaco-theme';
import type { ApiDiagnostic, CompletionItemDto, KeywordHoverDto, WorkspaceDocumentDto } from '@/lib/playground/api-client';

function modelUri(path: string): string {
  return `file:///workspace/${path}`;
}

// Grouped by document path so callers don't have to; diagnostics without a
// source location (workspace-shape rejections, which the playground should
// never actually trigger since it always sends a well-formed request) are
// dropped here rather than attached to the wrong file.
// Hints are questions about a valid model, so they get a lower severity.
export function applyDiagnosticMarkers(diagnostics: readonly ApiDiagnostic[], hints: readonly ApiDiagnostic[] = []): void {
  const byPath = new Map<string, { diagnostic: ApiDiagnostic; severity: monaco.MarkerSeverity }[]>();
  const add = (items: readonly ApiDiagnostic[], severity: monaco.MarkerSeverity) => {
    for (const diagnostic of items) {
      if (!diagnostic.location) continue;
      const entries = byPath.get(diagnostic.location.document) ?? [];
      entries.push({ diagnostic, severity });
      byPath.set(diagnostic.location.document, entries);
    }
  };
  add(diagnostics, monaco.MarkerSeverity.Error);
  add(hints, monaco.MarkerSeverity.Info);

  for (const model of monaco.editor.getModels()) {
    const path = model.uri.path.replace(/^\/workspace\//, '');
    const entries = byPath.get(path) ?? [];
    monaco.editor.setModelMarkers(
      model,
      'modeller-api',
      entries.map(({ diagnostic, severity }) => {
        const location = diagnostic.location!;
        const startColumn = Math.max(location.column, 1);
        return {
          severity,
          message: diagnostic.message,
          code: diagnostic.code,
          startLineNumber: Math.max(location.line, 1),
          startColumn,
          endLineNumber: Math.max(location.line, 1),
          endColumn: startColumn + Math.max(location.length, 1),
        };
      }),
    );
  }
}

export function PlaygroundEditor({
  documents,
  activePath,
  onChange,
  navigationTarget,
  provideCompletions,
  provideHover,
}: {
  documents: readonly WorkspaceDocumentDto[];
  activePath: string | undefined;
  onChange: (path: string, value: string) => void;
  navigationTarget?: { path: string; line: number; column: number; key: number };
  provideCompletions?: (path: string, line: number, column: number, signal: AbortSignal) => Promise<readonly CompletionItemDto[]>;
  provideHover?: (path: string, line: number, column: number, signal: AbortSignal) => Promise<KeywordHoverDto | null>;
}) {
  const containerRef = useRef<HTMLDivElement>(null);
  const editorRef = useRef<monaco.editor.IStandaloneCodeEditor | undefined>(undefined);
  const modelsRef = useRef<Map<string, monaco.editor.ITextModel>>(new Map());
  const onChangeRef = useRef(onChange);
  const provideCompletionsRef = useRef(provideCompletions);
  const provideHoverRef = useRef(provideHover);
  useEffect(() => {
    onChangeRef.current = onChange;
    provideCompletionsRef.current = provideCompletions;
    provideHoverRef.current = provideHover;
  });
  const [ready, setReady] = useState(false);

  useEffect(() => {
    const container = containerRef.current;
    if (!container) return;
    const models = modelsRef.current;
    let cancelled = false;
    let completion: monaco.IDisposable | undefined;
    let hover: monaco.IDisposable | undefined;

    void registerModellerLanguages(monaco).then(() => {
      // See the isCancelled-after-every-await note in languageclient-setup.ts —
      // React Strict Mode double-invokes this effect before the await settles.
      if (cancelled) return;
      watchMonacoTheme(monaco);
      editorRef.current = monaco.editor.create(container, MODELLER_EDITOR_OPTIONS);
      completion = monaco.languages.registerCompletionItemProvider('modeller-rml', {
        triggerCharacters: [' ', '"'],
        provideCompletionItems: async (model, position, _context, token) => {
          if (!provideCompletionsRef.current) return { suggestions: [] };
          const controller = new AbortController();
          token.onCancellationRequested(() => controller.abort());
          const path = model.uri.path.replace(/^\/workspace\//, '');
          await new Promise<void>((resolve) => {
            const timeout = setTimeout(resolve, 120);
            controller.signal.addEventListener('abort', () => { clearTimeout(timeout); resolve(); }, { once: true });
          });
          if (controller.signal.aborted) return { suggestions: [] };
          const items = await provideCompletionsRef.current(path, position.lineNumber, position.column, controller.signal);
          return { suggestions: items.map((item) => ({
            label: item.label, detail: item.detail, insertText: item.snippet ?? item.insertText,
            insertTextRules: item.snippet ? monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet : undefined,
            documentation: item.documentation ? { value: item.documentation } : undefined,
            kind: item.kind === 'keyword' ? monaco.languages.CompletionItemKind.Keyword : monaco.languages.CompletionItemKind.Reference,
            range: { startLineNumber: position.lineNumber, endLineNumber: position.lineNumber, startColumn: item.replacementStartColumn, endColumn: position.column },
          })) };
        },
      });
      hover = monaco.languages.registerHoverProvider('modeller-rml', {
        provideHover: async (model, position, token) => {
          const controller = new AbortController();
          token.onCancellationRequested(() => controller.abort());
          const path = model.uri.path.replace(/^\/workspace\//, '');
          const result = await provideHoverRef.current?.(path, position.lineNumber, position.column, controller.signal);
          if (!result) return null;
          return {
            contents: [{ value: result.markdown }],
            range: { startLineNumber: position.lineNumber, endLineNumber: position.lineNumber, startColumn: result.startColumn, endColumn: result.endColumn },
          };
        },
      });
      setReady(true);
    });

    return () => {
      cancelled = true;
      completion?.dispose();
      hover?.dispose();
      editorRef.current?.dispose();
      editorRef.current = undefined;
      for (const model of models.values()) model.dispose();
      models.clear();
    };
  }, []);

  useEffect(() => {
    if (!ready) return;
    for (const document of documents) {
      if (modelsRef.current.has(document.path)) continue;
      const model = monaco.editor.createModel(document.content, languageIdForPath(document.path), monaco.Uri.parse(modelUri(document.path)));
      model.onDidChangeContent(() => onChangeRef.current(document.path, model.getValue()));
      modelsRef.current.set(document.path, model);
    }
    if (activePath) {
      const model = modelsRef.current.get(activePath);
      if (model && editorRef.current && editorRef.current.getModel() !== model) editorRef.current.setModel(model);
    }
  }, [ready, documents, activePath]);

  useEffect(() => {
    if (!ready || !navigationTarget || activePath !== navigationTarget.path) return;
    editorRef.current?.setPosition({ lineNumber: navigationTarget.line, column: navigationTarget.column });
    editorRef.current?.revealLineInCenter(navigationTarget.line);
    editorRef.current?.focus();
  }, [ready, activePath, navigationTarget]);

  return <div ref={containerRef} className="editor-container" />;
}
