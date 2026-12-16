import type {
  IProcessRunner,
  IRegistryReader,
  RegistryPathSnapshot,
} from '../../DevDoctor.Core/index.ts';

export class WindowsRegistryReader implements IRegistryReader {
  private readonly processRunner: IProcessRunner;
  private readonly platform: string;

  constructor(processRunner: IProcessRunner, platform: string = process.platform) {
    this.processRunner = processRunner;
    this.platform = platform;
  }

  async readPathValues(): Promise<RegistryPathSnapshot> {
    if (this.platform !== 'win32') {
      return {userPath: null, machinePath: null};
    }

    const [userPath, machinePath] = await Promise.all([
      this.queryRegistryValue('HKCU\\Environment', 'Path'),
      this.queryRegistryValue(
        'HKLM\\SYSTEM\\CurrentControlSet\\Control\\Session Manager\\Environment',
        'Path',
      ),
    ]);

    return {userPath, machinePath};
  }

  private async queryRegistryValue(key: string, valueName: string): Promise<string | null> {
    const result = await this.processRunner.run({
      executable: 'reg.exe',
      args: ['query', key, '/v', valueName],
      timeoutMs: 3000,
    });

    if (result.timedOut || result.exitCode !== 0) {
      return null;
    }

    const line = result.stdout
      .split(/\r?\n/)
      .find((entry) => entry.toLowerCase().includes(valueName.toLowerCase()));
    if (!line) {
      return null;
    }

    const match = /\bREG_(?:EXPAND_)?SZ\s+(.+)$/i.exec(line.trim());
    return match?.[1]?.trim() ?? null;
  }
}
