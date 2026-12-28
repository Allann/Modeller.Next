// Starts the real Studio app, isolated from any Studio already installed or running: its own port,
// user data folder and app data folder. Native dialogs are recorded and answered by the test,
// because a real one blocks the app until a person selects a button.
import { spawn, spawnSync, execFileSync, type ChildProcess } from 'node:child_process';
import { once } from 'node:events';
import { cp, mkdir, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { createServer, type AddressInfo } from 'node:net';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { _electron, test as base, type ElectronApplication, type Page } from '@playwright/test';
import { strToU8, zipSync } from 'fflate';

const studioRoot = path.resolve(__dirname, '..', '..');
const samplesRoot = path.resolve(studioRoot, '..', '..', 'samples');
const packagedExecutable = process.env.MODELLER_STUDIO_EXECUTABLE;

export interface RecordedDialog {
  text: string;
  buttons: string[];
}

interface MainProcessGlobals {
  recordedDialogs: (RecordedDialog & { answer: (response: number) => void })[];
}

export class StudioApp {
  constructor(readonly electron: ElectronApplication, readonly port: number) {}

  static async launch(environment: StudioEnvironment, port: number): Promise<StudioApp> {
    const electron = await _electron.launch({
      executablePath: packagedExecutable,
      args: environment.launchArgs(),
      cwd: studioRoot,
      env: environment.processEnv(port),
    });
    await electron.evaluate(({ dialog }) => {
      const recorded = ((globalThis as unknown as MainProcessGlobals).recordedDialogs = []) as MainProcessGlobals['recordedDialogs'];
      dialog.showErrorBox = (title, content) => {
        recorded.push({ text: `${title}\n${content}`, buttons: [], answer: () => {} });
        // The app quits as soon as this returns, before a test could ask what was shown.
        console.log(`[dialog] ${JSON.stringify(`${title}\n${content}`)}`);
      };
      dialog.showMessageBox = ((...args: unknown[]) => new Promise((resolve) => {
        const options = args.at(-1) as Electron.MessageBoxOptions;
        recorded.push({
          text: `${options.message}\n${options.detail ?? ''}`,
          buttons: options.buttons ?? [],
          answer: (response) => resolve({ response, checkboxChecked: false }),
        });
      })) as typeof dialog.showMessageBox;
    });
    return new StudioApp(electron, port);
  }

  dialogs(): Promise<RecordedDialog[]> {
    return this.electron.evaluate(() =>
      (globalThis as unknown as MainProcessGlobals).recordedDialogs.map(({ text, buttons }) => ({ text, buttons })));
  }

  async selectInLatestDialog(button: string): Promise<void> {
    await this.electron.evaluate((_electron, label) => {
      const latest = (globalThis as unknown as MainProcessGlobals).recordedDialogs.at(-1)!;
      latest.answer(latest.buttons.indexOf(label));
    }, button);
  }

  async workspaceRoot(page: Page): Promise<string> {
    return page.evaluate(async () => ((await (await fetch('/api/workspace')).json()) as { root: string }).root);
  }

  killServer(): void {
    spawnSync('taskkill', ['/pid', String(this.serverPid()), '/f']);
  }

  private serverPid(): number {
    const listener = execFileSync('netstat', ['-ano'], { encoding: 'utf-8' })
      .split('\n')
      .find((line) => line.includes('LISTENING') && line.includes(`:${this.port} `));
    if (!listener) throw new Error(`No server is listening on port ${this.port}.`);
    return Number(listener.trim().split(/\s+/).at(-1));
  }
}

export class StudioEnvironment {
  private readonly apps: StudioApp[] = [];

  constructor(private readonly folder: string) {}

  /** Launches Studio, on a free port unless the test needs a specific one. */
  async launch(port?: number): Promise<StudioApp> {
    const app = await StudioApp.launch(this, port ?? (await findFreePort()));
    this.apps.push(app);
    return app;
  }

  /** Starts Studio again while it is running, the way a double-click on a workspace package does. */
  launchSecondInstance(port: number, packagePath: string): ChildProcess {
    const executable = packagedExecutable ?? (require('electron') as unknown as string);
    return spawn(executable, [...this.launchArgs(), packagePath], { cwd: studioRoot, env: this.processEnv(port), stdio: 'ignore' });
  }

  /** Copies a sample workspace, and makes it the one Studio opens at launch. */
  async openSampleAtLaunch(sample: string): Promise<string> {
    const root = path.join(this.folder, sample);
    await cp(path.join(samplesRoot, sample, '.modeller'), path.join(root, '.modeller'), { recursive: true });
    await cp(path.join(samplesRoot, sample, 'model'), path.join(root, 'model'), { recursive: true });
    await writeFile(path.join(this.userData, 'recent-workspaces.json'), JSON.stringify([root]));
    return root;
  }

  async createWorkspacePackage(): Promise<string> {
    const packagePath = path.join(this.folder, 'packaged.modeller-workspace');
    await writeFile(packagePath, zipSync({
      '.modeller/package.json': strToU8(JSON.stringify({ packageVersion: '1.0', packageKind: 'ModellerStudioWorkspace' })),
      '.modeller/config.json': strToU8(JSON.stringify({ version: '1.0', sources: ['model/packaged-context.modeller'] })),
      'model/packaged-context.modeller': strToU8('rml 1.0\ncontext Packaged\nend\n'),
    }));
    return packagePath;
  }

  async readUserData(file: string): Promise<string> {
    return readFile(path.join(this.userData, file), 'utf-8').catch(() => '');
  }

  launchArgs(): string[] {
    return [...(packagedExecutable ? [] : ['.']), `--user-data-dir=${this.userData}`];
  }

  processEnv(port: number): Record<string, string> {
    const env = { ...process.env, MODELLER_STUDIO_PORT: String(port), LOCALAPPDATA: path.join(this.folder, 'app-data') };
    // Set by some terminals and editors; each would change what the app does.
    for (const name of ['ELECTRON_RUN_AS_NODE', 'MODELLER_STUDIO_WORKSPACE', 'NODE_OPTIONS']) delete (env as NodeJS.ProcessEnv)[name];
    return env as Record<string, string>;
  }

  async prepare(): Promise<void> {
    await mkdir(this.userData, { recursive: true });
    await mkdir(path.join(this.folder, 'app-data'), { recursive: true });
  }

  async dispose(): Promise<void> {
    for (const app of this.apps) await app.electron.close().catch(() => {});
    await rm(this.folder, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
  }

  private get userData(): string {
    return path.join(this.folder, 'user-data');
  }
}

export async function findFreePort(): Promise<number> {
  const probe = createServer().listen(0, 'localhost');
  await once(probe, 'listening');
  const { port } = probe.address() as AddressInfo;
  await new Promise((resolve) => probe.close(resolve));
  return port;
}

export const test = base.extend<{ studio: StudioEnvironment }>({
  studio: async ({}, use) => {
    const environment = new StudioEnvironment(await mkdtemp(path.join(tmpdir(), 'modeller-smoke-')));
    await environment.prepare();
    await use(environment);
    await environment.dispose();
  },
});
