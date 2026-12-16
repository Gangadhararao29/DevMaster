import type {IFileSystem} from '../abstractions/EnvironmentAbstractions.ts';
import {joinPath, normalizePathSeparators} from '../detection/PathResolver.ts';
import {DetectionStatus, type DetectionResult} from '../models/DetectionResult.ts';
import {
  compareSemver,
  parseSemver,
  satisfiesDotNetGlobalJson,
  satisfiesRange,
} from './SemverMatcher.ts';

export type RequirementStatus = 'satisfied' | 'mismatch' | 'missing' | 'unknown';

export interface ProjectRequirement {
  readonly id: string;
  readonly toolId: string;
  readonly displayName: string;
  readonly sourceFile: string;
  readonly requiredExpression: string;
  readonly requiredKind: 'dotnet-global-json' | 'dotnet-tfm' | 'semver-range';
  readonly rollForward?: string;
  readonly allowPrerelease?: boolean;
}

export interface RequirementCheckRow {
  readonly requirement: ProjectRequirement;
  readonly toolStatus: DetectionStatus;
  readonly installedVersion: string | null;
  readonly matchingPath: string | null;
  readonly status: RequirementStatus;
  readonly summary: string;
}

export interface ProjectAnalysisReport {
  readonly projectPath: string;
  readonly projectName: string;
  readonly analyzedAt: string;
  readonly detectedFiles: readonly string[];
  readonly requirements: readonly ProjectRequirement[];
  readonly checks: readonly RequirementCheckRow[];
  readonly ready: boolean;
  readonly warnings: readonly string[];
}

const SKIP_DIRS = new Set([
  'node_modules',
  '.git',
  'bin',
  'obj',
  'dist',
  '.angular',
  '.vs',
  '.next',
]);

export class ProjectAnalyzer {
  private readonly fs: IFileSystem;
  private readonly platform: string;

  constructor(fs: IFileSystem, platform = 'win32') {
    this.fs = fs;
    this.platform = platform;
  }

  async analyze(
    projectFolder: string,
    detections: readonly DetectionResult[],
  ): Promise<ProjectAnalysisReport> {
    const normalizedRoot = normalizePathSeparators(projectFolder, this.platform);
    const exists = await this.fs.isDirectory(normalizedRoot);
    if (!exists) {
      throw new Error(`Project folder does not exist: ${normalizedRoot}`);
    }

    const manifests = await this.findManifestFiles(normalizedRoot);
    const requirements: ProjectRequirement[] = [];
    const warnings: string[] = [];

    for (const manifest of manifests) {
      const content = await this.fs.readTextFile(manifest.fullPath);
      if (content === null) {
        warnings.push(`Could not read ${manifest.relativePath}.`);
        continue;
      }

      if (manifest.fileName === 'global.json') {
        this.parseGlobalJson(manifest.relativePath, content, requirements, warnings);
      } else if (manifest.fileName.toLowerCase().endsWith('.csproj')) {
        this.parseCsproj(manifest.relativePath, content, requirements, warnings);
      } else if (manifest.fileName === 'package.json') {
        this.parsePackageJson(manifest.relativePath, content, requirements, warnings);
      } else if (manifest.fileName === '.nvmrc') {
        this.parseNvmrc(manifest.relativePath, content, requirements);
      }
    }

    const checks = requirements.map((req) => this.evaluateRequirement(req, detections));
    const ready = checks.every((c) => c.status === 'satisfied');

    const segments = normalizedRoot.split(/[\\/]+/).filter(Boolean);
    const projectName = segments[segments.length - 1] ?? normalizedRoot;

    return {
      projectPath: normalizedRoot,
      projectName,
      analyzedAt: new Date().toISOString(),
      detectedFiles: manifests.map((m) => m.relativePath),
      requirements,
      checks,
      ready,
      warnings,
    };
  }

  private async findManifestFiles(
    root: string,
  ): Promise<Array<{fileName: string; relativePath: string; fullPath: string}>> {
    const found: Array<{fileName: string; relativePath: string; fullPath: string}> = [];

    const walk = async (dir: string, relPrefix: string, depth: number): Promise<void> => {
      if (depth > 3) {
        return;
      }
      const entries = await this.fs.readDirectory(dir);
      const sorted = [...entries].sort((a, b) => a.localeCompare(b));

      for (const entry of sorted) {
        const fullPath = joinPath(dir, entry, this.platform);
        const relativePath = relPrefix ? `${relPrefix}/${entry}` : entry;

        if (await this.fs.isFile(fullPath)) {
          if (
            entry === 'global.json' ||
            entry === 'package.json' ||
            entry === '.nvmrc' ||
            entry.toLowerCase().endsWith('.csproj')
          ) {
            found.push({fileName: entry, relativePath, fullPath});
          }
          continue;
        }

        if (
          depth < 3 &&
          !SKIP_DIRS.has(entry) &&
          (await this.fs.isDirectory(fullPath))
        ) {
          await walk(fullPath, relativePath, depth + 1);
        }
      }
    };

    await walk(root, '', 0);
    return found;
  }

  private parseGlobalJson(
    relativePath: string,
    content: string,
    requirements: ProjectRequirement[],
    warnings: string[],
  ): void {
    try {
      const parsed = JSON.parse(content) as {
        sdk?: {version?: string; rollForward?: string; allowPrerelease?: boolean};
      };
      const version = parsed.sdk?.version?.trim();
      if (!version) {
        return;
      }
      requirements.push({
        id: `dotnet:${relativePath}`,
        toolId: 'dotnet',
        displayName: '.NET SDK',
        sourceFile: relativePath,
        requiredExpression: version,
        requiredKind: 'dotnet-global-json',
        rollForward: parsed.sdk?.rollForward ?? 'latestPatch',
        allowPrerelease: parsed.sdk?.allowPrerelease ?? true,
      });
    } catch {
      warnings.push(`Invalid JSON in ${relativePath}.`);
    }
  }

  private parseCsproj(
    relativePath: string,
    content: string,
    requirements: ProjectRequirement[],
    warnings: string[],
  ): void {
    const tfmMatch =
      /<TargetFrameworks?>\s*([^<]+?)\s*<\/TargetFrameworks?>/i.exec(content);
    if (!tfmMatch) {
      return;
    }

    const tfms = tfmMatch[1]
      .split(';')
      .map((s) => s.trim())
      .filter(Boolean);

    for (const tfm of tfms) {
      const netMatch = /^net(\d+)\.(\d+)(?:-.+)?$/i.exec(tfm);
      if (netMatch) {
        const major = Number.parseInt(netMatch[1], 10);
        const minor = Number.parseInt(netMatch[2], 10);
        const minVersion = `${major}.${minor}.0`;
        requirements.push({
          id: `dotnet:${relativePath}:${tfm}`,
          toolId: 'dotnet',
          displayName: '.NET SDK',
          sourceFile: relativePath,
          requiredExpression: `>=${minVersion} (${tfm})`,
          requiredKind: 'dotnet-tfm',
        });
      } else {
        warnings.push(`Unsupported TargetFramework "${tfm}" in ${relativePath}.`);
      }
    }
  }

  private parsePackageJson(
    relativePath: string,
    content: string,
    requirements: ProjectRequirement[],
    warnings: string[],
  ): void {
    try {
      const parsed = JSON.parse(content) as {
        engines?: {node?: string; npm?: string};
        packageManager?: string;
        dependencies?: Record<string, string>;
        devDependencies?: Record<string, string>;
      };

      if (parsed.engines?.node) {
        requirements.push({
          id: `nodejs:${relativePath}:engines`,
          toolId: 'nodejs',
          displayName: 'Node.js',
          sourceFile: relativePath,
          requiredExpression: parsed.engines.node.trim(),
          requiredKind: 'semver-range',
        });
      }

      if (parsed.engines?.npm) {
        requirements.push({
          id: `npm:${relativePath}:engines`,
          toolId: 'npm',
          displayName: 'npm',
          sourceFile: relativePath,
          requiredExpression: parsed.engines.npm.trim(),
          requiredKind: 'semver-range',
        });
      } else if (parsed.packageManager?.startsWith('npm@')) {
        const npmVer = parsed.packageManager.slice('npm@'.length).split('+')[0]?.trim();
        if (npmVer) {
          requirements.push({
            id: `npm:${relativePath}:packageManager`,
            toolId: 'npm',
            displayName: 'npm',
            sourceFile: relativePath,
            requiredExpression: `>=${npmVer}`,
            requiredKind: 'semver-range',
          });
        }
      }

      const allDeps = {
        ...(parsed.dependencies ?? {}),
        ...(parsed.devDependencies ?? {}),
      };
      const angularCliVer = allDeps['@angular/cli'];
      const angularCoreVer = allDeps['@angular/core'];
      if (angularCliVer || angularCoreVer) {
        const expr = angularCliVer ?? angularCoreVer;
        const parsedNg = parseSemver(expr.replace(/^[\^~>=<\s]+/, ''));
        const reqExpr = parsedNg ? `>=${parsedNg.major}.0.0` : '*';
        requirements.push({
          id: `angular-cli:${relativePath}`,
          toolId: 'angular-cli',
          displayName: 'Angular CLI',
          sourceFile: relativePath,
          requiredExpression: reqExpr,
          requiredKind: 'semver-range',
        });
      }
    } catch {
      warnings.push(`Invalid JSON in ${relativePath}.`);
    }
  }

  private parseNvmrc(
    relativePath: string,
    content: string,
    requirements: ProjectRequirement[],
  ): void {
    const line = content
      .split(/\r?\n/)
      .map((l) => l.trim())
      .find((l) => l.length > 0 && !l.startsWith('#'));

    if (!line) {
      return;
    }

    requirements.push({
      id: `nodejs:${relativePath}`,
      toolId: 'nodejs',
      displayName: 'Node.js',
      sourceFile: relativePath,
      requiredExpression: line,
      requiredKind: 'semver-range',
    });
  }

  private evaluateRequirement(
    req: ProjectRequirement,
    detections: readonly DetectionResult[],
  ): RequirementCheckRow {
    const detection = detections.find((d) => d.toolId === req.toolId);
    if (!detection) {
      return {
        requirement: req,
        toolStatus: DetectionStatus.Unknown,
        installedVersion: null,
        matchingPath: null,
        status: 'unknown',
        summary: `Tool "${req.toolId}" was not included in scan results.`,
      };
    }

    if (detection.status === DetectionStatus.Unknown) {
      return {
        requirement: req,
        toolStatus: detection.status,
        installedVersion: null,
        matchingPath: null,
        status: 'unknown',
        summary: detection.warnings[0] ?? `${req.displayName} probe failed; status unknown.`,
      };
    }

    if (detection.status === DetectionStatus.Missing) {
      return {
        requirement: req,
        toolStatus: detection.status,
        installedVersion: null,
        matchingPath: null,
        status: 'missing',
        summary: `${req.displayName} is not installed (requires ${req.requiredExpression}).`,
      };
    }

    const candidates =
      req.toolId === 'dotnet'
        ? detection.versions.filter((v) => v.kind === 'sdk')
        : detection.versions;

    if (candidates.length === 0) {
      return {
        requirement: req,
        toolStatus: detection.status,
        installedVersion: detection.activeVersion,
        matchingPath: detection.activePath,
        status: 'missing',
        summary: `No matching ${req.displayName} SDK installed (requires ${req.requiredExpression}).`,
      };
    }

    const matches = candidates.filter((candidate) =>
      this.versionMatchesRequirement(candidate.version, req),
    );

    if (matches.length > 0) {
      const preferred =
        matches.find((m) => m.isActive) ??
        [...matches].sort((a, b) => {
          const sa = parseSemver(a.version);
          const sb = parseSemver(b.version);
          return sa && sb ? compareSemver(sb, sa) : 0;
        })[0];

      const offPathNote = !preferred.isActive
        ? ' (installed off-PATH or inactive; switch version/PATH)'
        : '';

      return {
        requirement: req,
        toolStatus: detection.status,
        installedVersion: preferred.version,
        matchingPath: preferred.path,
        status: 'satisfied',
        summary: `Matched ${preferred.version}${offPathNote}`,
      };
    }

    const activeOrFirst = candidates.find((c) => c.isActive) ?? candidates[0];
    return {
      requirement: req,
      toolStatus: detection.status,
      installedVersion: activeOrFirst.version,
      matchingPath: activeOrFirst.path,
      status: 'mismatch',
      summary: `Found ${activeOrFirst.version}, but requires ${req.requiredExpression}.`,
    };
  }

  private versionMatchesRequirement(
    version: string,
    req: ProjectRequirement,
  ): boolean {
    if (req.requiredKind === 'dotnet-global-json') {
      return satisfiesDotNetGlobalJson(
        version,
        req.requiredExpression,
        req.rollForward ?? 'latestPatch',
        req.allowPrerelease ?? true,
      );
    }

    if (req.requiredKind === 'dotnet-tfm') {
      const expr = req.requiredExpression.split(' ')[0] ?? req.requiredExpression;
      return satisfiesRange(version, expr);
    }

    return satisfiesRange(version, req.requiredExpression);
  }
}
