import type {ProjectAnalysisReport, RequirementCheckRow} from '../analysis/ProjectAnalyzer.ts';
import {BUILTIN_TOOL_CATALOGUE} from '../catalogue/tools.ts';
import {DetectionStatus} from '../models/DetectionResult.ts';
import type {ToolDefinition} from '../models/ToolDefinition.ts';

export type PlanActionStatus =
  | 'pending-approval'
  | 'running'
  | 'verified'
  | 'failed'
  | 'cancelled'
  | 'investigation-required';

export interface PlanCommand {
  readonly runner: 'winget' | 'npm' | 'diagnostic';
  readonly executable: string;
  readonly args: readonly string[];
}

export interface PlanAction {
  readonly actionId: string;
  readonly toolId: string;
  readonly displayName: string;
  readonly actionKind: 'install' | 'update' | 'investigate' | 'repair';
  readonly wingetPackageId: string;
  readonly targetVersion: string;
  readonly installSource: string;
  readonly requiresAdmin: boolean;
  readonly expectedChanges: readonly string[];
  readonly verificationProcedure: string;
  readonly targetDescription: string;
  readonly reason: string;
  readonly command: PlanCommand;
  status: PlanActionStatus;
  logs: string[];
}

export interface RemediationPlan {
  readonly planId: string;
  readonly projectPath: string;
  readonly createdAt: string;
  readonly expiresAt: string;
  readonly actions: PlanAction[];
}

export const DEFAULT_PLAN_TTL_MS = 15 * 60 * 1000;
const VALID_EXACT_VERSION = /^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.]+)?$/;

export class PlanGenerator {
  private readonly catalogue: readonly ToolDefinition[];

  constructor(catalogue: readonly ToolDefinition[] = BUILTIN_TOOL_CATALOGUE) {
    this.catalogue = catalogue;
  }

  createPlan(
    report: ProjectAnalysisReport,
    planId: string,
    options: {nowMs?: number; ttlMs?: number} = {},
  ): RemediationPlan {
    const nowMs = options.nowMs ?? Date.now();
    const ttlMs = options.ttlMs ?? DEFAULT_PLAN_TTL_MS;
    const actions: PlanAction[] = [];
    const seenTools = new Set<string>();

    for (const check of report.checks) {
      if (check.status === 'satisfied') {
        continue;
      }
      if (seenTools.has(check.requirement.toolId)) {
        continue;
      }

      const def = this.catalogue.find((t) => t.id === check.requirement.toolId);
      if (!def) {
        continue;
      }

      seenTools.add(def.id);
      actions.push(this.buildAction(def, check, actions.length + 1));
    }

    const orderIndex = new Map(this.catalogue.map((t, idx) => [t.id, idx]));
    actions.sort(
      (a, b) => (orderIndex.get(a.toolId) ?? 999) - (orderIndex.get(b.toolId) ?? 999),
    );

    return {
      planId,
      projectPath: report.projectPath,
      createdAt: new Date(nowMs).toISOString(),
      expiresAt: new Date(nowMs + ttlMs).toISOString(),
      actions,
    };
  }

  createToolInstallPlan(
    toolId: string,
    planId: string,
    reason: string,
    options: {
      targetVersion?: string;
      actionKind?: 'install' | 'update';
      nowMs?: number;
      ttlMs?: number;
    } = {},
  ): RemediationPlan {
    const def = this.catalogue.find((t) => t.id === toolId);
    if (!def) {
      throw new Error(`Tool "${toolId}" is not in the built-in catalogue.`);
    }

    const nowMs = options.nowMs ?? Date.now();
    const ttlMs = options.ttlMs ?? DEFAULT_PLAN_TTL_MS;
    const requestedVersion = options.targetVersion?.trim();
    const safeVersion =
      requestedVersion && VALID_EXACT_VERSION.test(requestedVersion)
        ? requestedVersion
        : undefined;
    const actionKind = options.actionKind ?? 'install';
    const command = this.buildCatalogueCommand(def, actionKind, safeVersion);
    const targetVersion = safeVersion ?? 'latest';

    return {
      planId,
      projectPath: '',
      createdAt: new Date(nowMs).toISOString(),
      expiresAt: new Date(nowMs + ttlMs).toISOString(),
      actions: [
        {
          actionId: `${planId}-1`,
          toolId: def.id,
          displayName: def.displayName,
          actionKind,
          wingetPackageId: def.wingetPackageId,
          targetVersion,
          installSource: def.installStrategy === 'npm-global' ? 'npm registry' : 'winget',
          requiresAdmin: this.doesToolRequireAdmin(def.id),
          expectedChanges: this.describeExpectedChanges(def, actionKind, targetVersion),
          verificationProcedure: this.describeVerification(def, targetVersion),
          targetDescription:
            def.installStrategy === 'npm-global'
              ? `@angular/cli (${targetVersion} via npm)`
              : `${def.wingetPackageId} (${targetVersion} via WinGet)`,
          reason,
          command,
          status: 'pending-approval',
          logs: [],
        },
      ],
    };
  }

  createRetryAction(
    original: PlanAction,
    newActionId: string,
  ): PlanAction {
    return {
      ...original,
      actionId: newActionId,
      status: 'pending-approval',
      logs: [],
    };
  }

  private buildAction(
    def: ToolDefinition,
    check: RequirementCheckRow,
    index: number,
  ): PlanAction {
    if (check.status === 'unknown' || check.toolStatus === DetectionStatus.Unknown) {
      return {
        actionId: `act-${index}-${def.id}`,
        toolId: def.id,
        displayName: def.displayName,
        actionKind: 'investigate',
        wingetPackageId: def.wingetPackageId,
        targetVersion: check.requirement.requiredExpression,
        installSource: 'manual-diagnostic',
        requiresAdmin: false,
        expectedChanges: [
          `No automatic installation will be run for ${def.displayName} while detection status is Unknown.`,
        ],
        verificationProcedure: `Verify ${def.executables[0]} runs cleanly on PATH and re-scan the workstation.`,
        targetDescription: `Investigate ${def.displayName} (${check.requirement.requiredExpression}) before installing`,
        reason: `${check.requirement.sourceFile}: ${check.summary}`,
        command: {
          runner: 'diagnostic',
          executable: def.executables[0] ?? def.id,
          args: [...def.versionArgs],
        },
        status: 'investigation-required',
        logs: [],
      };
    }

    if (check.toolStatus === DetectionStatus.Unhealthy) {
      return {
        actionId: `act-${index}-${def.id}`,
        toolId: def.id,
        displayName: def.displayName,
        actionKind: 'repair',
        wingetPackageId: def.wingetPackageId,
        targetVersion: 'repair-or-reinstall',
        installSource: def.installStrategy === 'npm-global' ? 'npm registry' : 'winget',
        requiresAdmin: this.doesToolRequireAdmin(def.id),
        expectedChanges: [
          `Repair or reinstall ${def.displayName} via ${def.wingetPackageId}`,
          'Re-read Windows Registry PATH and verify executable probe succeeds',
        ],
        verificationProcedure: this.describeVerification(def, 'healthy'),
        targetDescription: `Repair unhealthy ${def.displayName} (${def.wingetPackageId})`,
        reason: `${check.requirement.sourceFile}: ${check.summary}`,
        command: this.buildCatalogueCommand(def, 'update'),
        status: 'pending-approval',
        logs: [],
      };
    }

    const actionKind = check.status === 'mismatch' ? 'update' : 'install';
    const command = this.buildCatalogueCommand(def, actionKind);
    const targetVersion = this.deriveDisplayTargetVersion(check.requirement.requiredExpression);

    return {
      actionId: `act-${index}-${def.id}`,
      toolId: def.id,
      displayName: def.displayName,
      actionKind,
      wingetPackageId: def.wingetPackageId,
      targetVersion,
      installSource: def.installStrategy === 'npm-global' ? 'npm registry' : 'winget',
      requiresAdmin: this.doesToolRequireAdmin(def.id),
      expectedChanges: this.describeExpectedChanges(def, actionKind, targetVersion),
      verificationProcedure: this.describeVerification(def, targetVersion),
      targetDescription:
        def.installStrategy === 'npm-global'
          ? `@angular/cli (satisfies ${check.requirement.requiredExpression})`
          : `${def.wingetPackageId} (satisfies ${check.requirement.requiredExpression})`,
      reason: `${check.requirement.sourceFile}: ${check.summary}`,
      command,
      status: 'pending-approval',
      logs: [],
    };
  }

  private buildCatalogueCommand(
    def: ToolDefinition,
    actionKind: 'install' | 'update' = 'install',
    exactVersion?: string,
  ): PlanCommand {
    if (def.installStrategy === 'npm-global' && def.installArgs) {
      const args = [...def.installArgs];
      if (exactVersion && args[args.length - 1] === '@angular/cli') {
        args[args.length - 1] = `@angular/cli@${exactVersion}`;
      }
      return {
        runner: 'npm',
        executable: 'npm',
        args,
      };
    }

    const verb = actionKind === 'update' ? 'upgrade' : 'install';
    const args = [
      verb,
      '--id',
      def.wingetPackageId,
      '--exact',
      ...(exactVersion ? ['--version', exactVersion] : []),
      '--accept-source-agreements',
      '--accept-package-agreements',
    ];
    return {
      runner: 'winget',
      executable: 'winget',
      args,
    };
  }

  private deriveDisplayTargetVersion(expr: string): string {
    const clean = expr.trim();
    if (!clean || clean === '*') return 'latest';
    return clean;
  }

  private doesToolRequireAdmin(toolId: string): boolean {
    return toolId === 'dotnet' || toolId === 'docker' || toolId === 'git';
  }

  private describeExpectedChanges(
    def: ToolDefinition,
    actionKind: 'install' | 'update',
    targetVersion: string,
  ): string[] {
    if (def.installStrategy === 'npm-global') {
      return [
        `Install global npm package @angular/cli (${targetVersion})`,
        'Refresh PATH lookup and probe ng version',
      ];
    }
    return [
      `${actionKind === 'update' ? 'Upgrade' : 'Install'} ${def.wingetPackageId} (${targetVersion}) via WinGet`,
      'Refresh user & machine PATH from Windows Registry',
    ];
  }

  private describeVerification(def: ToolDefinition, targetVersion: string): string {
    return `Refresh PATH, run ${def.executables[0] ?? def.id} ${def.versionArgs.join(' ')}, and verify ${targetVersion} is active.`;
  }
}
