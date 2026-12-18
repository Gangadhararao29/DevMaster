import {satisfiesRange} from '../analysis/SemverMatcher.ts';
import {BUILTIN_TOOL_CATALOGUE} from '../catalogue/tools.ts';
import {DetectionStatus, type DetectionResult} from '../models/DetectionResult.ts';

export interface ProfileToolRule {
  readonly toolId: string;
  readonly required: boolean;
  readonly compatibleRange: string;
  readonly recommendedVersion: string;
  readonly validationRule?: string;
}

export interface DevelopmentProfile {
  readonly id: string;
  readonly name: string;
  readonly description: string;
  readonly isBuiltIn: boolean;
  readonly rules: readonly ProfileToolRule[];
}

export interface ProfileCheckItem {
  readonly rule: ProfileToolRule;
  readonly displayName: string;
  readonly toolStatus: DetectionStatus;
  readonly installedVersion: string | null;
  readonly status: 'satisfied' | 'mismatch' | 'missing' | 'unknown' | 'unhealthy';
  readonly meetsRecommended: boolean;
  readonly summary: string;
}

export interface ProfileValidationReport {
  readonly profile: DevelopmentProfile;
  readonly checkedAt: string;
  readonly ready: boolean;
  readonly requiredSatisfied: number;
  readonly requiredTotal: number;
  readonly optionalSatisfied: number;
  readonly optionalTotal: number;
  readonly checks: readonly ProfileCheckItem[];
}

export const BUILTIN_DEVELOPMENT_PROFILES: readonly DevelopmentProfile[] = [
  {
    id: 'dotnet-developer',
    name: '.NET Developer',
    description: 'Core .NET SDK, Git, VS Code, and optional Docker tooling for backend & cloud services.',
    isBuiltIn: true,
    rules: [
      {
        toolId: 'dotnet',
        required: true,
        compatibleRange: '>=8.0.0',
        recommendedVersion: '10.0.100',
        validationRule: 'Requires at least one .NET 8+ SDK available on PATH.',
      },
      {
        toolId: 'git',
        required: true,
        compatibleRange: '>=2.40.0',
        recommendedVersion: '2.47.1',
        validationRule: 'Git CLI must be reachable for source control.',
      },
      {
        toolId: 'vscode',
        required: false,
        compatibleRange: '>=1.85.0',
        recommendedVersion: '1.96.2',
        validationRule: 'Recommended editor for C# Dev Kit workflows.',
      },
      {
        toolId: 'docker',
        required: false,
        compatibleRange: '>=24.0.0',
        recommendedVersion: '27.4.0',
        validationRule: 'Optional container runtime for local Aspire/Compose dependencies.',
      },
    ],
  },
  {
    id: 'angular-developer',
    name: 'Angular Developer',
    description: 'Node.js LTS, npm, Angular CLI, and Git for modern Angular SPAs.',
    isBuiltIn: true,
    rules: [
      {
        toolId: 'nodejs',
        required: true,
        compatibleRange: '>=20.0.0',
        recommendedVersion: '22.14.0',
        validationRule: 'Active Node.js runtime >=20.0.0 required for Angular CLI.',
      },
      {
        toolId: 'npm',
        required: true,
        compatibleRange: '>=10.0.0',
        recommendedVersion: '10.9.9',
      },
      {
        toolId: 'angular-cli',
        required: true,
        compatibleRange: '>=18.0.0',
        recommendedVersion: '19.1.4',
      },
      {
        toolId: 'git',
        required: true,
        compatibleRange: '>=2.40.0',
        recommendedVersion: '2.47.1',
      },
      {
        toolId: 'vscode',
        required: false,
        compatibleRange: '>=1.85.0',
        recommendedVersion: '1.96.2',
      },
    ],
  },
  {
    id: 'fullstack-developer',
    name: 'Full Stack Developer',
    description: 'Combined .NET + Node.js/Angular workstation profile with container support.',
    isBuiltIn: true,
    rules: [
      {
        toolId: 'dotnet',
        required: true,
        compatibleRange: '>=8.0.0',
        recommendedVersion: '10.0.100',
      },
      {
        toolId: 'nodejs',
        required: true,
        compatibleRange: '>=20.0.0',
        recommendedVersion: '22.14.0',
      },
      {
        toolId: 'npm',
        required: true,
        compatibleRange: '>=10.0.0',
        recommendedVersion: '10.9.9',
      },
      {
        toolId: 'angular-cli',
        required: false,
        compatibleRange: '>=18.0.0',
        recommendedVersion: '19.1.4',
      },
      {
        toolId: 'git',
        required: true,
        compatibleRange: '>=2.40.0',
        recommendedVersion: '2.47.1',
      },
      {
        toolId: 'docker',
        required: false,
        compatibleRange: '>=24.0.0',
        recommendedVersion: '27.4.0',
      },
      {
        toolId: 'vscode',
        required: false,
        compatibleRange: '>=1.85.0',
        recommendedVersion: '1.96.2',
      },
    ],
  },
  {
    id: 'devops-developer',
    name: 'DevOps Developer',
    description: 'Docker, Git, Python automation, and Node.js tooling for CI/CD and containers.',
    isBuiltIn: true,
    rules: [
      {
        toolId: 'docker',
        required: true,
        compatibleRange: '>=24.0.0',
        recommendedVersion: '27.4.0',
        validationRule: 'Docker CLI and daemon must be operational.',
      },
      {
        toolId: 'git',
        required: true,
        compatibleRange: '>=2.40.0',
        recommendedVersion: '2.47.1',
      },
      {
        toolId: 'python',
        required: true,
        compatibleRange: '>=3.11.0',
        recommendedVersion: '3.12.7',
      },
      {
        toolId: 'nodejs',
        required: false,
        compatibleRange: '>=20.0.0',
        recommendedVersion: '22.14.0',
      },
      {
        toolId: 'vscode',
        required: false,
        compatibleRange: '>=1.85.0',
        recommendedVersion: '1.96.2',
      },
    ],
  },
  {
    id: 'python-developer',
    name: 'Python Developer',
    description: 'Python 3.11+, Git, VS Code, and optional Docker for data and API development.',
    isBuiltIn: true,
    rules: [
      {
        toolId: 'python',
        required: true,
        compatibleRange: '>=3.11.0',
        recommendedVersion: '3.12.7',
        validationRule: 'Real Python installation (not Microsoft Store alias stub).',
      },
      {
        toolId: 'git',
        required: true,
        compatibleRange: '>=2.40.0',
        recommendedVersion: '2.47.1',
      },
      {
        toolId: 'vscode',
        required: false,
        compatibleRange: '>=1.85.0',
        recommendedVersion: '1.96.2',
      },
      {
        toolId: 'docker',
        required: false,
        compatibleRange: '>=24.0.0',
        recommendedVersion: '27.4.0',
      },
    ],
  },
];

export function parseDevelopmentProfile(input: unknown): DevelopmentProfile {
  if (typeof input !== 'object' || input === null) {
    throw new Error('Profile payload must be an object.');
  }

  const record = input as Record<string, unknown>;
  const id = requireNonEmpty(record.id, 'id').replace(/[^a-z0-9-_]/gi, '-').toLowerCase();
  const name = requireNonEmpty(record.name, 'name');
  const description = typeof record.description === 'string' ? record.description.trim() : '';

  if (!Array.isArray(record.rules) || record.rules.length === 0) {
    throw new Error('Profile must include at least one tool rule.');
  }

  const knownIds = new Set(BUILTIN_TOOL_CATALOGUE.map((t) => t.id));
  const seenTools = new Set<string>();
  const rules: ProfileToolRule[] = [];

  for (const rawRule of record.rules) {
    if (typeof rawRule !== 'object' || rawRule === null) {
      throw new Error('Profile rule must be an object.');
    }
    const r = rawRule as Record<string, unknown>;
    const toolId = requireNonEmpty(r.toolId, 'rule.toolId');
    if (!knownIds.has(toolId)) {
      throw new Error(`Unknown toolId "${toolId}" in profile.`);
    }
    if (seenTools.has(toolId)) {
      throw new Error(`Duplicate rule for toolId "${toolId}".`);
    }
    seenTools.add(toolId);

    const compatibleRange = requireNonEmpty(r.compatibleRange, `${toolId}.compatibleRange`);
    const recommendedVersion = requireNonEmpty(r.recommendedVersion, `${toolId}.recommendedVersion`);

    rules.push({
      toolId,
      required: Boolean(r.required),
      compatibleRange,
      recommendedVersion,
      ...(typeof r.validationRule === 'string' && r.validationRule.trim()
        ? {validationRule: r.validationRule.trim()}
        : {}),
    });
  }

  return {
    id,
    name,
    description,
    isBuiltIn: false,
    rules,
  };
}

export function evaluateProfile(
  profile: DevelopmentProfile,
  detections: readonly DetectionResult[],
): ProfileValidationReport {
  const checks: ProfileCheckItem[] = profile.rules.map((rule) => {
    const def = BUILTIN_TOOL_CATALOGUE.find((t) => t.id === rule.toolId);
    const displayName = def?.displayName ?? rule.toolId;
    const det = detections.find((d) => d.toolId === rule.toolId);

    if (!det || det.status === DetectionStatus.Unknown) {
      return {
        rule,
        displayName,
        toolStatus: det?.status ?? DetectionStatus.Unknown,
        installedVersion: null,
        status: 'unknown',
        meetsRecommended: false,
        summary: det?.warnings[0] ?? `${displayName} status is unknown.`,
      };
    }

    if (det.status === DetectionStatus.Missing) {
      return {
        rule,
        displayName,
        toolStatus: det.status,
        installedVersion: null,
        status: 'missing',
        meetsRecommended: false,
        summary: `${displayName} is missing (requires ${rule.compatibleRange}).`,
      };
    }

    if (det.status === DetectionStatus.Unhealthy) {
      return {
        rule,
        displayName,
        toolStatus: det.status,
        installedVersion: det.activeVersion,
        status: 'unhealthy',
        meetsRecommended: false,
        summary: det.warnings[0] ?? `${displayName} installation is unhealthy.`,
      };
    }

    const candidates =
      rule.toolId === 'dotnet'
        ? det.versions.filter((v) => v.kind === 'sdk')
        : det.versions;
    const matching = candidates.filter((v) => satisfiesRange(v.version, rule.compatibleRange));
    const activeOrBest = matching.find((v) => v.isActive) ?? matching[0] ?? candidates[0];

    if (!activeOrBest || matching.length === 0) {
      return {
        rule,
        displayName,
        toolStatus: det.status,
        installedVersion: activeOrBest?.version ?? null,
        status: 'mismatch',
        meetsRecommended: false,
        summary: activeOrBest
          ? `Found ${activeOrBest.version}, requires ${rule.compatibleRange}.`
          : `No compatible ${displayName} version found (${rule.compatibleRange}).`,
      };
    }

    const meetsRecommended = satisfiesRange(activeOrBest.version, `>=${rule.recommendedVersion}`);
    return {
      rule,
      displayName,
      toolStatus: det.status,
      installedVersion: activeOrBest.version,
      status: 'satisfied',
      meetsRecommended,
      summary: meetsRecommended
        ? `Matched ${activeOrBest.version} (meets recommended ${rule.recommendedVersion}).`
        : `Compatible ${activeOrBest.version} (recommended ${rule.recommendedVersion}).`,
    };
  });

  const requiredChecks = checks.filter((c) => c.rule.required);
  const optionalChecks = checks.filter((c) => !c.rule.required);
  const requiredSatisfied = requiredChecks.filter((c) => c.status === 'satisfied').length;
  const optionalSatisfied = optionalChecks.filter((c) => c.status === 'satisfied').length;

  return {
    profile,
    checkedAt: new Date().toISOString(),
    ready: requiredChecks.every((c) => c.status === 'satisfied'),
    requiredSatisfied,
    requiredTotal: requiredChecks.length,
    optionalSatisfied,
    optionalTotal: optionalChecks.length,
    checks,
  };
}

function requireNonEmpty(value: unknown, field: string): string {
  if (typeof value !== 'string' || value.trim().length === 0) {
    throw new Error(`Profile field "${field}" must be a non-empty string.`);
  }
  return value.trim();
}
