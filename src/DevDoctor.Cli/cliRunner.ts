import {startLocalDesktopServer} from '../DevDoctor.App/localServer.ts';
import {runCheck} from './checkCommand.ts';
import {runScan} from './scanCommand.ts';

export async function runCli(argv: readonly string[]): Promise<number> {
  const args = argv.slice(2);
  const command = args[0] ?? 'serve';
  const jsonFlag = args.includes('--json');
  const offlineFlag = args.includes('--offline');

  if (command === '--help' || command === '-h') {
    process.stdout.write(
      [
        'Dev Doctor CLI',
        '',
        'Usage:',
        '  devdoctor scan [--json] [--offline]  Scan installed SDKs, tools, and feeds',
        '  devdoctor check <folder> [--json]    Check machine against project manifests',
        '  devdoctor serve                      Start local workbench on 127.0.0.1',
      ].join('\n') + '\n',
    );
    return 0;
  }

  if (command === 'scan') {
    return runScan(jsonFlag, {offline: offlineFlag});
  }

  if (command === 'check') {
    const target = args.find((a, idx) => idx > 0 && !a.startsWith('-')) ?? '.';
    return runCheck(target, jsonFlag);
  }

  if (command === 'serve') {
    const server = await startLocalDesktopServer({host: '127.0.0.1', port: 0});
    process.stdout.write(`Dev Doctor Workbench running at ${server.url}\n`);
    process.stdout.write('Press Ctrl+C to stop.\n');

    await new Promise<void>((resolve) => {
      const shutdown = () => {
        void server.close().finally(() => resolve());
      };
      process.on('SIGINT', shutdown);
      process.on('SIGTERM', shutdown);
    });
    return 0;
  }

  process.stderr.write(`Unknown command "${command}". Run with --help for usage.\n`);
  return 1;
}
