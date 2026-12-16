import crypto from 'node:crypto';
import {
  BUILTIN_DEVELOPMENT_PROFILES,
  ToolScanner,
  evaluateProfile,
  parseDevelopmentProfile,
  type DevelopmentProfile,
  type ProfileValidationReport,
} from '../DevDoctor.Core/index.ts';
import {
  NodeEnvironmentProvider,
  NodeFileSystem,
  ProcessRunner,
  RefreshedEnvironmentProvider,
  SqliteStore,
  WindowsRegistryReader,
} from '../DevDoctor.Infrastructure/index.ts';
import {getDefaultDbPath} from '../DevDoctor.App/localServer.ts';

export function loadAllProfiles(store: SqliteStore): DevelopmentProfile[] {
  const customRows = store.listProfiles();
  const customProfiles: DevelopmentProfile[] = [];
  for (const row of customRows) {
    try {
      customProfiles.push(parseDevelopmentProfile(JSON.parse(row.payloadJson)));
    } catch {
      // Ignore corrupt profile rows
    }
  }
  const builtInIds = new Set(BUILTIN_DEVELOPMENT_PROFILES.map((p) => p.id));
  return [
    ...BUILTIN_DEVELOPMENT_PROFILES.map((b) => {
      const override = customProfiles.find((c) => c.id === b.id);
      return override ? {...override, isBuiltIn: true} : b;
    }),
    ...customProfiles.filter((c) => !builtInIds.has(c.id)),
  ];
}

export function formatProfileList(profiles: readonly DevelopmentProfile[]): string {
  const lines: string[] = ['Dev Doctor — Development Profiles', ''];
  for (const profile of profiles) {
    const origin = profile.isBuiltIn ? 'built-in' : 'custom';
    const requiredCount = profile.rules.filter((r) => r.required).length;
    lines.push(`${profile.id} (${origin}) — ${profile.name}`);
    lines.push(`  ${profile.description}`);
    lines.push(`  Required tools (${requiredCount}): ${profile.rules.filter((r) => r.required).map((r) => `${r.toolId} (${r.compatibleRange})`).join(', ') || 'none'}`);
    lines.push('');
  }
  return lines.join('\n').trimEnd();
}

export function formatProfileCheckReport(report: ProfileValidationReport): string {
  const lines: string[] = [
    `Dev Doctor — Profile Check: ${report.profile.name} (${report.profile.id})`,
    `Required Satisfied: ${report.requiredSatisfied}/${report.requiredTotal}`,
    '',
  ];

  for (const check of report.checks) {
    const reqTag = check.rule.required ? 'REQUIRED' : 'OPTIONAL';
    lines.push(
      `[${check.status.toUpperCase()}] ${check.displayName} (${reqTag}) | Required: ${check.rule.compatibleRange} | Installed: ${check.installedVersion ?? '-'} | ${check.summary}`,
    );
  }

  lines.push('');
  lines.push(`Profile Ready: ${report.ready ? 'YES' : 'NO'}`);
  return lines.join('\n');
}

export async function runProfileList(
  jsonOutput: boolean,
  options: {dbPath?: string} = {},
): Promise<number> {
  const store = new SqliteStore(options.dbPath ?? getDefaultDbPath());
  try {
    const profiles = loadAllProfiles(store);
    if (jsonOutput) {
      process.stdout.write(`${JSON.stringify({profiles}, null, 2)}\n`);
    } else {
      process.stdout.write(`${formatProfileList(profiles)}\n`);
    }
    return 0;
  } finally {
    store.close();
  }
}

export async function runProfileCheck(
  profileSelector: string,
  jsonOutput: boolean,
  options: {dbPath?: string; offline?: boolean} = {},
): Promise<number> {
  const store = new SqliteStore(options.dbPath ?? getDefaultDbPath());
  try {
    const profiles = loadAllProfiles(store);
    const needle = profileSelector.trim().toLowerCase();
    const profile = profiles.find(
      (p) => p.id.toLowerCase() === needle || p.name.toLowerCase() === needle,
    );
    if (!profile) {
      process.stderr.write(`Unknown profile "${profileSelector}". Run "devdoctor profile list" to view available profiles.\n`);
      return 1;
    }

    const processRunner = new ProcessRunner();
    const fs = new NodeFileSystem();
    const baseEnv = new NodeEnvironmentProvider();
    const registry = new WindowsRegistryReader(processRunner);
    const registrySnapshot = await registry.readPathValues();
    const env =
      baseEnv.platform === 'win32'
        ? new RefreshedEnvironmentProvider(baseEnv, registrySnapshot)
        : baseEnv;

    const scanner = new ToolScanner(processRunner, fs, env);
    const detections = await scanner.scanAll();
    const report = evaluateProfile(profile, detections);

    store.insertHistory({
      id: crypto.randomUUID(),
      scannedAt: report.checkedAt,
      kind: 'profile-check',
      projectPath: `profile:${profile.id}`,
      projectName: profile.name,
      ready: report.ready,
      summary: `${profile.name}: ${report.requiredSatisfied}/${report.requiredTotal} required tools satisfied`,
      payloadJson: JSON.stringify(report),
    });

    if (jsonOutput) {
      process.stdout.write(`${JSON.stringify(report, null, 2)}\n`);
    } else {
      process.stdout.write(`${formatProfileCheckReport(report)}\n`);
    }

    return report.ready ? 0 : 2;
  } finally {
    store.close();
  }
}
