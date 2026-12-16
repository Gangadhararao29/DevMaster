import os from 'node:os';
import path from 'node:path';
import type {
  IEnvironmentProvider,
  KnownDirectoryKey,
} from '../../DevDoctor.Core/index.ts';

export class NodeEnvironmentProvider implements IEnvironmentProvider {
  readonly platform: string = process.platform;
  readonly pathSeparator: string = path.delimiter;

  getPathEntries(): readonly string[] {
    const rawPath = process.env.PATH ?? process.env.Path ?? '';
    return rawPath
      .split(this.pathSeparator)
      .map((entry) => entry.trim())
      .filter((entry) => entry.length > 0);
  }

  getKnownDirectory(key: KnownDirectoryKey): string | undefined {
    switch (key) {
      case 'Home':
        return process.env.HOME || os.homedir();
      case 'UserProfile':
        return process.env.USERPROFILE || os.homedir();
      case 'LocalAppData':
        return process.env.LOCALAPPDATA;
      case 'AppData':
        return process.env.APPDATA;
      case 'ProgramFiles':
        return process.env.ProgramFiles;
      case 'ProgramFilesX86':
        return process.env['ProgramFiles(x86)'];
      case 'NvmHome':
        return process.env.NVM_HOME;
      case 'NvmSymlink':
        return process.env.NVM_SYMLINK;
      default:
        return undefined;
    }
  }
}
