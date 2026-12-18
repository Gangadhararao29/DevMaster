import {startLocalDesktopServer} from '../DevDoctor.App/localServer.ts';
import {runCheck, runDependencyCheck} from './checkCommand.ts';
import {runProfileCheck, runProfileList} from './profileCommand.ts';
import {runReportExport, type ReportExportFormat} from './reportCommand.ts';
import {runScan} from './scanCommand.ts';

function readOptionValue(args: readonly string[], flag: string): string | undefined {
  for (let i = 0; i < args.length; i += 1) {
    const arg = args[i];
    if (arg === flag) {
      const next = args[i + 1];
      return next && !next.startsWith('-') ? next : undefined;
    }
    if (arg.startsWith(`${flag}=`)) {
      return arg.slice(flag.length + 1);
    }
  }
  return undefined;
}

export function formatCliHelp(): string {
  return [
    'Dev Doctor CLI',
    '',
    'Usage:',
    '  devdoctor scan [--json] [--offline] [--strict]',
    '      Scan installed SDKs, tools, PATH health, and release feeds',
    '  devdoctor check <folder> [--json] [--deps] [--offline]',
    '      Check machine against project manifests (and dependencies with --deps)',
    '  devdoctor deps <folder> [--json] [--offline]',
    '      Analyze project package manifests, lockfiles, compatibility, and advisories',
    '  devdoctor profile list [--json]',
    '      List built-in and saved development profiles',
    '  devdoctor profile check <id-or-name> [--json] [--offline]',
    '      Validate machine tools against a development profile',
    '  devdoctor report export [--format json|markdown|winget|manifest] [--out <file>] [--project <folder>] [--deps] [--profile <id>]',
    '      Export diagnostic reports, WinGet DSC YAML, or team manifests',
    '  devdoctor serve [--port <port>]',
    '      Start local workbench bound to 127.0.0.1 (ephemeral port by default)',
  ].join('\n');
}

export async function runCli(argv: readonly string[]): Promise<number> {
  const args = argv.slice(2);
  const command = args[0] ?? 'serve';
  const jsonFlag = args.includes('--json');
  const offlineFlag = args.includes('--offline');
  const strictFlag = args.includes('--strict');
  const depsFlag = args.includes('--deps');

  if (command === '--help' || command === '-h' || command === 'help') {
    process.stdout.write(`${formatCliHelp()}\n`);
    return 0;
  }

  if (command === 'scan') {
    return runScan(jsonFlag, {
      offline: offlineFlag,
      failOnUnhealthy: strictFlag,
    });
  }

  if (command === 'check') {
    const target = args.find((a, idx) => idx > 0 && !a.startsWith('-')) ?? '.';
    return runCheck(target, jsonFlag, {
      includeDeps: depsFlag,
      offline: offlineFlag,
    });
  }

  if (command === 'deps') {
    const target = args.find((a, idx) => idx > 0 && !a.startsWith('-')) ?? '.';
    return runDependencyCheck(target, jsonFlag, {
      offline: offlineFlag,
    });
  }

  if (command === 'profile') {
    const subcommand = args[1] ?? 'list';
    if (subcommand === 'list') {
      return runProfileList(jsonFlag);
    }
    if (subcommand === 'check') {
      const selector = args.find((a, idx) => idx > 1 && !a.startsWith('-'));
      if (!selector) {
        process.stderr.write('Missing profile identifier. Usage: devdoctor profile check <id-or-name> [--json]\n');
        return 1;
      }
      return runProfileCheck(selector, jsonFlag, {offline: offlineFlag});
    }
    process.stderr.write(`Unknown profile subcommand "${subcommand}". Use "list" or "check".\n`);
    return 1;
  }

  if (command === 'report') {
    const subcommand = args[1] ?? 'export';
    if (subcommand !== 'export') {
      process.stderr.write(`Unknown report subcommand "${subcommand}". Use "export".\n`);
      return 1;
    }
    const rawFormat = (readOptionValue(args, '--format') ?? 'json').toLowerCase();
    const allowedFormats: readonly ReportExportFormat[] = ['json', 'markdown', 'winget', 'manifest'];
    if (!allowedFormats.includes(rawFormat as ReportExportFormat)) {
      process.stderr.write(
        `Unsupported report format "${rawFormat}". Expected one of: ${allowedFormats.join(', ')}.\n`,
      );
      return 1;
    }
    return runReportExport({
      format: rawFormat as ReportExportFormat,
      outFile: readOptionValue(args, '--out'),
      projectFolder: readOptionValue(args, '--project'),
      profileSelector: readOptionValue(args, '--profile'),
      includeDeps: depsFlag,
      offline: offlineFlag,
    });
  }

  if (command === 'serve') {
    const portArg = readOptionValue(args, '--port');
    let requestedPort = 0;
    if (portArg !== undefined) {
      const parsed = Number(portArg);
      if (!Number.isInteger(parsed) || parsed < 0 || parsed > 65535) {
        process.stderr.write(`Invalid port "${portArg}". Expected integer between 0 and 65535.\n`);
        return 1;
      }
      requestedPort = parsed;
    }

    const server = await startLocalDesktopServer({host: '127.0.0.1', port: requestedPort});
    process.stdout.write(`Dev Doctor Workbench running at ${server.url}\n`);
    process.stdout.write('Press Ctrl+C to stop.\n');

    await new Promise<void>((resolve) => {
      let closing = false;
      const shutdown = () => {
        if (closing) return;
        closing = true;
        process.off('SIGINT', shutdown);
        process.off('SIGTERM', shutdown);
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
