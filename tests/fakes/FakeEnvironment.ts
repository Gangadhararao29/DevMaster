import type {
  IEnvironmentProvider,
  IFileSystem,
  IProcessRunner,
  IRegistryReader,
  KnownDirectoryKey,
  ProcessRunRequest,
  ProcessRunResult,
  RegistryPathSnapshot,
} from '../../src/DevDoctor.Core/index.ts';
import {normalizePathKey, normalizePathSeparators} from '../../src/DevDoctor.Core/index.ts';

type ProcessHandler = (request: ProcessRunRequest) => ProcessRunResult;

export class FakeProcessRunner implements IProcessRunner {
  readonly calls: ProcessRunRequest[] = [];
  private readonly handlers = new Map<string, ProcessHandler>();
  private readonly platform: string;

  constructor(platform = 'win32') {
    this.platform = platform;
  }

  register(
    executable: string,
    args: readonly string[],
    result: ProcessRunResult | ProcessHandler,
  ): void {
    const key = this.buildKey(executable, args);
    this.handlers.set(
      key,
      typeof result === 'function' ? result : () => result,
    );
  }

  async run(request: ProcessRunRequest): Promise<ProcessRunResult> {
    this.calls.push(request);
    const handler = this.handlers.get(this.buildKey(request.executable, request.args));
    if (!handler) {
      return {
        exitCode: 1,
        stdout: '',
        stderr: `Unexpected command: ${request.executable} ${request.args.join(' ')}`,
        timedOut: false,
      };
    }
    return handler(request);
  }

  private buildKey(executable: string, args: readonly string[]): string {
    return `${normalizePathKey(executable, this.platform)}|${args.join('\u0000')}`;
  }
}

export class FakeFileSystem implements IFileSystem {
  private readonly files = new Map<string, {path: string; size: number}>();
  private readonly contents = new Map<string, string>();
  private readonly dirs = new Map<string, string>();
  private readonly symlinks = new Set<string>();
  private readonly realPaths = new Map<string, string>();
  private readonly platform: string;

  constructor(platform = 'win32') {
    this.platform = platform;
  }

  addFile(filePath: string, sizeOrContent: number | string = 1024): void {
    const normalized = normalizePathSeparators(filePath, this.platform);
    const key = normalizePathKey(normalized, this.platform);
    if (typeof sizeOrContent === 'string') {
      this.contents.set(key, sizeOrContent);
      this.files.set(key, {path: normalized, size: sizeOrContent.length});
    } else {
      this.files.set(key, {path: normalized, size: sizeOrContent});
    }

    const sep = this.platform === 'win32' ? '\\' : '/';
    const parts = normalized.split(sep);
    for (let i = 1; i < parts.length; i += 1) {
      const dir = parts.slice(0, i).join(sep) || sep;
      this.dirs.set(normalizePathKey(dir, this.platform), dir);
    }
  }

  addDirectory(dirPath: string): void {
    const normalized = normalizePathSeparators(dirPath, this.platform);
    this.dirs.set(normalizePathKey(normalized, this.platform), normalized);
  }

  addSymlink(targetPath: string, isDir = true): void {
    const normalized = normalizePathSeparators(targetPath, this.platform);
    const key = normalizePathKey(normalized, this.platform);
    this.symlinks.add(key);
    if (isDir) {
      this.addDirectory(normalized);
    } else {
      this.addFile(normalized);
    }
  }

  setRealPath(aliasPath: string, canonicalPath: string): void {
    this.realPaths.set(
      normalizePathKey(aliasPath, this.platform),
      normalizePathSeparators(canonicalPath, this.platform),
    );
  }

  async exists(targetPath: string): Promise<boolean> {
    const key = normalizePathKey(targetPath, this.platform);
    return this.files.has(key) || this.dirs.has(key);
  }

  async isFile(targetPath: string): Promise<boolean> {
    return this.files.has(normalizePathKey(targetPath, this.platform));
  }

  async isDirectory(targetPath: string): Promise<boolean> {
    return this.dirs.has(normalizePathKey(targetPath, this.platform));
  }

  async isSymbolicLink(targetPath: string): Promise<boolean> {
    return this.symlinks.has(normalizePathKey(targetPath, this.platform));
  }

  async realPath(targetPath: string): Promise<string | null> {
    const key = normalizePathKey(targetPath, this.platform);
    return this.realPaths.get(key) ?? normalizePathSeparators(targetPath, this.platform);
  }

  async readDirectory(dirPath: string): Promise<readonly string[]> {
    const sep = this.platform === 'win32' ? '\\' : '/';
    const normalizedDir = normalizePathSeparators(dirPath, this.platform);
    const dirKey = normalizePathKey(normalizedDir, this.platform);
    const prefixKey = dirKey.endsWith(sep) ? dirKey : `${dirKey}${sep}`;
    const children = new Map<string, string>();

    const allEntries = [
      ...[...this.files.entries()].map(([k, v]) => [k, v.path] as const),
      ...this.dirs.entries(),
    ];

    for (const [candidateKey, originalPath] of allEntries) {
      if (!candidateKey.startsWith(prefixKey)) {
        continue;
      }
      const rest = originalPath.slice(prefixKey.length);
      const firstSegment = rest.split(sep)[0];
      if (firstSegment) {
        const segKey = this.platform === 'win32' ? firstSegment.toLowerCase() : firstSegment;
        if (!children.has(segKey)) {
          children.set(segKey, firstSegment);
        }
      }
    }

    return [...children.values()];
  }

  async getFileSize(filePath: string): Promise<number | null> {
    const entry = this.files.get(normalizePathKey(filePath, this.platform));
    return entry?.size ?? null;
  }

  async readTextFile(filePath: string): Promise<string | null> {
    return this.contents.get(normalizePathKey(filePath, this.platform)) ?? null;
  }
}

export class FakeEnvironmentProvider implements IEnvironmentProvider {
  readonly platform: string;
  readonly pathSeparator: string;
  private readonly pathEntries: readonly string[];
  private readonly knownDirs: Partial<Record<KnownDirectoryKey, string>>;

  constructor(options: {
    platform?: string;
    pathEntries?: readonly string[];
    knownDirs?: Partial<Record<KnownDirectoryKey, string>>;
  } = {}) {
    this.platform = options.platform ?? 'win32';
    this.pathSeparator = this.platform === 'win32' ? ';' : ':';
    this.pathEntries = options.pathEntries ?? [];
    this.knownDirs = options.knownDirs ?? {};
  }

  getPathEntries(): readonly string[] {
    return this.pathEntries;
  }

  getKnownDirectory(key: KnownDirectoryKey): string | undefined {
    return this.knownDirs[key];
  }
}

export class FakeRegistryReader implements IRegistryReader {
  private readonly snapshot: RegistryPathSnapshot;

  constructor(snapshot: RegistryPathSnapshot = {userPath: null, machinePath: null}) {
    this.snapshot = snapshot;
  }

  async readPathValues(): Promise<RegistryPathSnapshot> {
    return this.snapshot;
  }
}
