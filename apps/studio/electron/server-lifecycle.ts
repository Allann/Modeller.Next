// Owns the local server process from start to quit, and decides what happens when it exits while
// Studio is open (issue #138): the user chooses Restart or Close. No `import 'electron'` here, so
// it can be unit-tested under plain Node — main.ts supplies the dialog, window and quit actions.
import type { ChildProcess } from 'node:child_process';

export type ServerExitChoice = 'restart' | 'close';

export interface ServerLifecycleHost {
  // `activeWorkspace` is undefined until a workspace has loaded, i.e. always on the first start.
  spawn(activeWorkspace: string | undefined): ChildProcess;
  waitUntilReady(): Promise<void>;
  kill(pid: number): void;
  askRestartOrClose(diagnostic: string): Promise<ServerExitChoice>;
  onRestarted(): void;
  quit(): void;
}

const MAX_DIAGNOSTIC_OUTPUT = 1000;
// 'exit' can arrive before the last of stderr, which usually holds the reason for a crash. 'close'
// follows once stderr is drained, but never does if a descendant still holds the pipe open.
const STDERR_DRAIN_MS = 500;

export function describeServerExit(code: number | null, signal: NodeJS.Signals | null, errorOutput: string): string {
  const cause = signal ? `The server was stopped by signal ${signal}.` : `The server exited with code ${code}.`;
  const output = errorOutput.trim().slice(-MAX_DIAGNOSTIC_OUTPUT);
  return output ? `${cause}\n\n${output}` : cause;
}

function whenExited(child: ChildProcess): Promise<string> {
  let errorOutput = '';
  child.stderr?.on('data', (chunk: Buffer) => {
    errorOutput = (errorOutput + chunk.toString('utf-8')).slice(-MAX_DIAGNOSTIC_OUTPUT);
  });
  return new Promise((resolve) => {
    child.once('error', (error) => resolve(`The server process failed: ${error.message}`));
    child.once('exit', (code, signal) => {
      const finish = () => resolve(describeServerExit(code, signal, errorOutput));
      child.once('close', finish);
      setTimeout(finish, STDERR_DRAIN_MS);
    });
  });
}

export class ServerLifecycle {
  // The workspace a restarted server must open. Studio's window keeps its open documents across a
  // restart, so a server on any other workspace would save them into the wrong folder.
  activeWorkspace: string | undefined;

  private child: ChildProcess | undefined;
  private stopping = false;

  constructor(private readonly host: ServerLifecycleHost) {}

  /** Starts the server for the first time. Rejects, with nothing left running, if it fails. */
  async start(): Promise<void> {
    await this.launch();
  }

  /** Stops the server on purpose: no exit from here on asks the user anything. */
  stop(): void {
    this.stopping = true;
    this.killCurrent();
  }

  private async launch(): Promise<void> {
    const child = this.host.spawn(this.activeWorkspace);
    this.child = child;
    const exited = whenExited(child).then((diagnostic) => {
      // A dead process's pid can be reused, so it must not be killed later.
      if (this.child === child) this.child = undefined;
      return diagnostic;
    });
    const exitedBeforeReady = exited.then((diagnostic) => { throw new Error(diagnostic); });
    try {
      await Promise.race([this.host.waitUntilReady(), exitedBeforeReady]);
    } catch (error) {
      this.killCurrent();
      throw error;
    }
    void exited.then((diagnostic) => this.recover(diagnostic));
  }

  private async recover(firstDiagnostic: string): Promise<void> {
    let diagnostic = firstDiagnostic;
    while (!this.stopping) {
      const choice = await this.host.askRestartOrClose(diagnostic);
      if (this.stopping) return;
      if (choice === 'close') {
        this.host.quit();
        return;
      }
      try {
        await this.launch();
        this.host.onRestarted();
        return;
      } catch (error) {
        diagnostic = error instanceof Error ? error.message : String(error);
      }
    }
  }

  private killCurrent(): void {
    if (this.child?.pid) this.host.kill(this.child.pid);
    this.child = undefined;
  }
}
