import type {
  IEnvironmentProvider,
  IFileSystem,
  IProcessRunner,
  RegistryPathSnapshot,
} from '../abstractions/EnvironmentAbstractions.ts';
import {
  findBrokenPathEntries,
  normalizePathKey,
  type PathDiagnosticFinding,
} from '../detection/PathResolver.ts';
import {DetectionStatus, type DetectionResult} from '../models/DetectionResult.ts';

export type HealthState = 'healthy' | 'degraded' | 'unhealthy' | 'unknown';

export interface HealthCheckItem {
  readonly id: string;
  readonly category: 'path' | 'resolution' | 'runtime' | 'service' | 'integrity';
  readonly title: string;
  readonly status: HealthState;
  readonly summary: string;
  readonly details?: string;
  readonly toolId?: string;
}

export interface EnvironmentHealthReport {
  readonly checkedAt: string;
  readonly overallStatus: HealthState;
  readonly summary: string;
  readonly checks: readonly HealthCheckItem[];
}

export class EnvironmentHealthService {
  private readonly processRunner: IProcessRunner;
  private readonly fs: IFileSystem;
  private readonly env: IEnvironmentProvider;

  constructor(
    processRunner: IProcessRunner,
    fs: IFileSystem,
    env: IEnvironmentProvider,
  ) {
    this.processRunner = processRunner;
    this.fs = fs;
    this.env = env;
  }

  async evaluate(
    detections: readonly DetectionResult[],
    pathFindings: readonly PathDiagnosticFinding[],
    registrySnapshot?: RegistryPathSnapshot,
  ): Promise<EnvironmentHealthReport> {
    const checks: HealthCheckItem[] = [];

    // 1. PATH configuration health (broken entries, duplicates, registry drift)
    const brokenPathEntries = await findBrokenPathEntries(this.env, this.fs);
    const rawEntries = this.env.getPathEntries();
    const seenKeys = new Set<string>();
    const duplicateEntries: string[] = [];
    for (const entry of rawEntries) {
      const key = normalizePathKey(entry, this.env.platform);
      if (seenKeys.has(key)) duplicateEntries.push(entry);
      else seenKeys.add(key);
    }
    const registryDriftFindings = pathFindings.filter((f) => f.code === 'registry-drift');

    if (brokenPathEntries.length > 0 || registryDriftFindings.length > 0) {
      checks.push({
        id: 'health-path-config',
        category: 'path',
        title: 'PATH Configuration',
        status: 'degraded',
        summary: `${brokenPathEntries.length} broken PATH entries, ${registryDriftFindings.length} registry drift items.`,
        details: [
          ...brokenPathEntries.map((b) => `Missing folder: ${b}`),
          ...registryDriftFindings.map((r) => r.message),
        ].join(' | '),
      });
    } else {
      checks.push({
        id: 'health-path-config',
        category: 'path',
        title: 'PATH Configuration',
        status: 'healthy',
        summary:
          duplicateEntries.length > 0
            ? `${rawEntries.length} PATH entries verified (${duplicateEntries.length} duplicate entries).`
            : `${rawEntries.length} PATH entries verified with no broken paths.`,
      });
    }

    // 2. Multiple executable resolution & conflicts
    const conflictDetections = detections.filter((d) => d.status === DetectionStatus.Conflict);
    const offPathDetections = detections.filter(
      (d) =>
        (d.status === DetectionStatus.Installed || d.status === DetectionStatus.Conflict) &&
        !d.activePath &&
        d.versions.length > 0,
    );

    if (conflictDetections.length > 0) {
      checks.push({
        id: 'health-resolution',
        category: 'resolution',
        title: 'Executable Resolution',
        status: 'degraded',
        summary: `${conflictDetections.length} tool(s) have conflicting executables on PATH.`,
        details: conflictDetections
          .map((d) => `${d.displayName}: ${d.pathResolution?.shadowedPaths.join(', ') ?? d.warnings[0] ?? ''}`)
          .join(' | '),
      });
    } else if (offPathDetections.length > 0) {
      checks.push({
        id: 'health-resolution',
        category: 'resolution',
        title: 'Executable Resolution',
        status: 'degraded',
        summary: `${offPathDetections.length} installed tool(s) are missing from PATH.`,
        details: offPathDetections.map((d) => d.displayName).join(', '),
      });
    } else {
      checks.push({
        id: 'health-resolution',
        category: 'resolution',
        title: 'Executable Resolution',
        status: 'healthy',
        summary: 'All detected tools resolve cleanly without PATH shadowing.',
      });
    }

    // 3. Runtime availability & broken install paths
    const unhealthyTools = detections.filter((d) => d.status === DetectionStatus.Unhealthy);
    const unknownTools = detections.filter((d) => d.status === DetectionStatus.Unknown);
    const dotnetDet = detections.find((d) => d.toolId === 'dotnet');
    const dotnetRuntimeOnly =
      dotnetDet &&
      dotnetDet.versions.length > 0 &&
      dotnetDet.versions.every((v) => v.kind === 'runtime');

    if (unhealthyTools.length > 0) {
      checks.push({
        id: 'health-runtime',
        category: 'runtime',
        title: 'Runtime Availability',
        status: 'unhealthy',
        summary: `${unhealthyTools.map((t) => t.displayName).join(', ')} failed operational probes.`,
        details: unhealthyTools.flatMap((t) => t.warnings).join(' | '),
      });
    } else if (dotnetRuntimeOnly || unknownTools.length > 0) {
      checks.push({
        id: 'health-runtime',
        category: 'runtime',
        title: 'Runtime Availability',
        status: 'degraded',
        summary: dotnetRuntimeOnly
          ? '.NET runtimes found without an SDK; build tooling unavailable.'
          : `${unknownTools.length} tool probe(s) returned Unknown status.`,
      });
    } else {
      checks.push({
        id: 'health-runtime',
        category: 'runtime',
        title: 'Runtime Availability',
        status: 'healthy',
        summary: 'Installed runtimes and SDKs respond cleanly to health probes.',
      });
    }

    // 4. Docker daemon availability (separated from CLI presence)
    const dockerDet = detections.find((d) => d.toolId === 'docker');
    if (dockerDet && dockerDet.versions.length > 0) {
      const dockerBin = dockerDet.activePath ?? dockerDet.versions[0]?.path;
      if (dockerBin) {
        const daemonProbe = await this.processRunner.run({
          executable: dockerBin,
          args: ['info', '--format', '{{.ServerVersion}}'],
          timeoutMs: 2500,
        });
        if (!daemonProbe.timedOut && daemonProbe.exitCode === 0 && daemonProbe.stdout.trim()) {
          checks.push({
            id: 'health-docker-service',
            category: 'service',
            title: 'Docker Daemon Service',
            status: 'healthy',
            toolId: 'docker',
            summary: `Docker engine reachable (server ${daemonProbe.stdout.trim()}).`,
          });
        } else {
          checks.push({
            id: 'health-docker-service',
            category: 'service',
            title: 'Docker Daemon Service',
            status: 'degraded',
            toolId: 'docker',
            summary: 'Docker CLI is installed, but the Docker daemon is not running or unreachable.',
            details: daemonProbe.timedOut
              ? 'Timed out querying docker info.'
              : daemonProbe.stderr.trim() || undefined,
          });
        }
      }
    } else {
      checks.push({
        id: 'health-docker-service',
        category: 'service',
        title: 'Docker Daemon Service',
        status: 'unknown',
        toolId: 'docker',
        summary: 'Docker CLI is not installed; container daemon check skipped.',
      });
    }

    // 5. Broken installation paths check (verify discovered installPaths still exist)
    const missingInstallPaths: string[] = [];
    for (const det of detections) {
      for (const p of det.installPaths ?? []) {
        if (!(await this.fs.exists(p))) {
          missingInstallPaths.push(`${det.displayName}: ${p}`);
        }
      }
    }
    if (this.env.platform === 'win32' && registrySnapshot) {
      const regEntries = [
        ...(registrySnapshot.machinePath?.split(this.env.pathSeparator) ?? []),
        ...(registrySnapshot.userPath?.split(this.env.pathSeparator) ?? []),
      ]
        .map((e) => e.trim())
        .filter(Boolean);
      for (const regDir of regEntries) {
        if (!(await this.fs.isDirectory(regDir))) {
          missingInstallPaths.push(`Registry PATH missing folder: ${regDir}`);
        }
      }
    }

    checks.push({
      id: 'health-install-integrity',
      category: 'integrity',
      title: 'Installation Path Integrity',
      status: missingInstallPaths.length > 0 ? 'degraded' : 'healthy',
      summary:
        missingInstallPaths.length > 0
          ? `${missingInstallPaths.length} broken installation or registry path(s) found.`
          : 'All detected executable and registry paths exist on disk.',
      ...(missingInstallPaths.length > 0 ? {details: missingInstallPaths.join(' | ')} : {}),
    });

    const overallStatus: HealthState = checks.some((c) => c.status === 'unhealthy')
      ? 'unhealthy'
      : checks.some((c) => c.status === 'degraded')
        ? 'degraded'
        : 'healthy';

    const degradedCount = checks.filter((c) => c.status === 'degraded' || c.status === 'unhealthy').length;
    const summary =
      overallStatus === 'healthy'
        ? 'Workstation environment is operationally healthy.'
        : `${degradedCount} environment health check(s) need attention.`;

    return {
      checkedAt: new Date().toISOString(),
      overallStatus,
      summary,
      checks,
    };
  }
}
