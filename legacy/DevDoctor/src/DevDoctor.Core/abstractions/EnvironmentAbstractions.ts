export interface ProcessRunRequest {
  readonly executable: string;
  readonly args: readonly string[];
  readonly cwd?: string;
  readonly timeoutMs?: number;
}

export interface ProcessRunResult {
  readonly exitCode: number | null;
  readonly stdout: string;
  readonly stderr: string;
  readonly timedOut: boolean;
  readonly errorMessage?: string;
}

export interface IProcessRunner {
  run(request: ProcessRunRequest): Promise<ProcessRunResult>;
}

export interface IFileSystem {
  exists(targetPath: string): Promise<boolean>;
  isFile(targetPath: string): Promise<boolean>;
  isDirectory(targetPath: string): Promise<boolean>;
  isSymbolicLink?(targetPath: string): Promise<boolean>;
  realPath?(targetPath: string): Promise<string | null>;
  readDirectory(dirPath: string): Promise<readonly string[]>;
  getFileSize(filePath: string): Promise<number | null>;
  readTextFile(filePath: string): Promise<string | null>;
}

export type KnownDirectoryKey =
  | 'Home'
  | 'UserProfile'
  | 'LocalAppData'
  | 'AppData'
  | 'ProgramFiles'
  | 'ProgramFilesX86'
  | 'NvmHome'
  | 'NvmSymlink';

export interface IEnvironmentProvider {
  readonly platform: string;
  readonly pathSeparator: string;
  getPathEntries(): readonly string[];
  getKnownDirectory(key: KnownDirectoryKey): string | undefined;
}

export interface RegistryPathSnapshot {
  readonly userPath: string | null;
  readonly machinePath: string | null;
}

export interface IRegistryReader {
  readPathValues(): Promise<RegistryPathSnapshot>;
}
