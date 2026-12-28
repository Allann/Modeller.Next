import { readFile } from 'node:fs/promises';
import path from 'node:path';
import { isWorkspaceRelative } from './path-safety';
import {
  openWorkspacePackage,
  resolveWorkspacePackageArgument,
  WorkspacePackageOpenError,
} from './workspace-package';

export interface ModellerConfig {
  version: string;
  sources: string[];
  logicalOutputRoot?: string;
  templatePack?: string;
  parameters?: { projectName?: string };
  [key: string]: unknown;
}

export interface Workspace {
  root: string;
  sources: string[];
  logicalOutputRoot: string;
  ideEntryPoint?: string;
  openedFromPackage?: boolean;
}

// Matches `modeller init`'s own default (src/Modeller.Cli/CliApplication.cs's Init) for a
// config.json that doesn't declare one explicitly.
const DEFAULT_LOGICAL_OUTPUT_ROOT = 'generated';

// Thrown for a directory that doesn't have a `.modeller/config.json` — distinguished from other
// I/O failures so callers can tell "not a recognised workspace" (expected user input, worth a
// friendly message) apart from an unexpected read/parse error.
export class WorkspaceNotFoundError extends Error {
  constructor(root: string) {
    super(`"${root}" isn't a recognised Modeller workspace (no .modeller/config.json found there).`);
    this.name = 'WorkspaceNotFoundError';
  }
}

export { WorkspacePackageOpenError };

// The active workspace, switchable at runtime (see setWorkspaceRoot) rather than fixed for the
// life of the process — a local developer can point Studio at a different sample, or any other
// workspace directory, without restarting.
//
// Held on globalThis, not in a module variable: Next bundles the API routes separately from
// server.ts (which spawns the language server), so this module is loaded twice in one process.
// With a module variable, POST /api/workspace switched only the routes' copy, and the language
// server kept checking documents against the workspace Studio started with.
const activeWorkspaceHolder = globalThis as typeof globalThis & { modellerActiveWorkspace?: Workspace };

export function resolveWorkspaceRoot(): string {
  const activeWorkspace = activeWorkspaceHolder.modellerActiveWorkspace;
  if (activeWorkspace) return activeWorkspace.root;
  const configured = process.env.MODELLER_STUDIO_WORKSPACE;
  if (configured) return path.resolve(configured);
  return path.resolve(process.cwd(), '..', '..', 'samples', 'child-care');
}

async function readWorkspace(root: string): Promise<Workspace> {
  const configPath = path.join(root, '.modeller', 'config.json');
  let raw: string;
  try {
    raw = await readFile(configPath, 'utf-8');
  } catch {
    throw new WorkspaceNotFoundError(root);
  }
  const config = JSON.parse(raw) as ModellerConfig;
  const sources = (config.sources ?? []).filter((source) => isWorkspaceRelative(source));
  const logicalOutputRoot = config.logicalOutputRoot && isWorkspaceRelative(config.logicalOutputRoot)
    ? config.logicalOutputRoot
    : DEFAULT_LOGICAL_OUTPUT_ROOT;
  return { root, sources, logicalOutputRoot, ideEntryPoint: await readIdeEntryPoint(root, config) };
}

// IDE handoff is adapter metadata, not generation meaning. A template pack may name one generated
// project entry point, relative to the configured output root. An unreadable or older pack simply
// has no declaration; the Electron shell then uses its limited project-marker fallback.
async function readIdeEntryPoint(root: string, config: ModellerConfig): Promise<string | undefined> {
  if (!config.templatePack || !isWorkspaceRelative(config.templatePack)) return undefined;
  try {
    const raw = await readFile(path.join(root, config.templatePack), 'utf-8');
    const pack = JSON.parse(raw) as { ideEntryPoint?: unknown };
    if (typeof pack.ideEntryPoint !== 'string') return undefined;
    const entryPoint = pack.ideEntryPoint.replaceAll('{projectName}', config.parameters?.projectName ?? '');
    return entryPoint && isWorkspaceRelative(entryPoint) ? entryPoint : undefined;
  } catch {
    return undefined;
  }
}

export async function loadWorkspace(): Promise<Workspace> {
  if (activeWorkspaceHolder.modellerActiveWorkspace) return activeWorkspaceHolder.modellerActiveWorkspace;
  const packagePath = resolveWorkspacePackageArgument();
  const workspace = packagePath
    ? { ...(await readWorkspace(await openWorkspacePackage(packagePath))), openedFromPackage: true }
    : await readWorkspace(resolveWorkspaceRoot());
  activeWorkspaceHolder.modellerActiveWorkspace = workspace;
  return workspace;
}

// Points the active workspace at a different local directory, or at a `.modeller-workspace`
// package to extract and switch to in one step — the same package path a second double-clicked
// file association forwards (see electron/main.ts's second-instance handler). `requestedRoot`
// names the workspace's own root, not a path within one, so it is resolved and read as given
// rather than checked with isWorkspaceRelative (that check guards paths *inside* an
// already-selected workspace — see isKnownSource/resolveSourcePath below). Throws
// WorkspaceNotFoundError if the directory has no `.modeller/config.json`, or
// WorkspacePackageOpenError if the package is malformed, leaving the previously active workspace
// untouched.
export async function setWorkspaceRoot(requestedRoot: string): Promise<Workspace> {
  if (requestedRoot.toLowerCase().endsWith('.modeller-workspace')) {
    const root = await openWorkspacePackage(requestedRoot);
    const workspace = { ...(await readWorkspace(root)), openedFromPackage: true };
    activeWorkspaceHolder.modellerActiveWorkspace = workspace;
    return workspace;
  }
  const root = path.resolve(requestedRoot);
  const workspace = await readWorkspace(root);
  activeWorkspaceHolder.modellerActiveWorkspace = workspace;
  return workspace;
}

export function isKnownSource(workspace: Workspace, relativePath: string): boolean {
  return isWorkspaceRelative(relativePath) && workspace.sources.includes(relativePath);
}

export function resolveSourcePath(workspace: Workspace, relativePath: string): string {
  return path.join(workspace.root, relativePath);
}
