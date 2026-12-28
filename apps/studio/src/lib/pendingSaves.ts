// Edits not yet known to be on disk, by document path. An autosave that fails (the local server
// has stopped) stays here, so WorkbenchShell can send it again once the server is back — even if
// its tab was closed in the meantime.
export class PendingSaves {
  private readonly contents = new Map<string, string>();

  record(path: string, content: string): void {
    this.contents.set(path, content);
  }

  // Only settles the content that was actually saved: a newer edit made while that save was in
  // flight is still pending.
  confirm(path: string, savedContent: string): void {
    if (this.contents.get(path) === savedContent) this.contents.delete(path);
  }

  // The user chose the version on disk, so this edit must not be sent later.
  discard(path: string): void {
    this.contents.delete(path);
  }

  entries(): [path: string, content: string][] {
    return [...this.contents];
  }

  clear(): void {
    this.contents.clear();
  }
}
