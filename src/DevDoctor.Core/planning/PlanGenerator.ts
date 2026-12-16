import type {ProjectAnalysisReport, RequirementCheckRow} from '../analysis/ProjectAnalyzer.ts';
import {BUILTIN_TOOL_CATALOGUE} from '../catalogue/tools.ts';
import type {ToolDefinition} from '../models/ToolDefinition.ts';

export type PlanActionStatus =
  | 'pending-approval'
  | 'running'
  | 'verified'
  | 'failed';

export interface PlanCommand {
  readonly runner: 'winget' | 'npm';
  readonly executable: string;
  readonly args: readonly string[];
}

export interface PlanAction {
  readonly actionId: string;
  readonly toolId: string;
  readonly displayName: string;
  readonly actionKind: 'install' | 'update';
  readonly wingetPackageId: string;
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
  readonly actions: PlanAction[];
}

export class PlanGenerator {
  private readonly catalogue: readonly ToolDefinition[];

  constructor(catalogue: readonly ToolDefinition[] = BUILTIN_TOOL_CATALOGUE) {
    this.catalogue = catalogue;
  }

  createPlan(
    report: ProjectAnalysisReport,
    planId: string,
  ): RemediationPlan {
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
      createdAt: new Date().toISOString(),
      actions,
    };
  }

  createToolInstallPlan(
    toolId: string,
    planId: string,
    reason: string,
  ): RemediationPlan {
    const def = this.catalogue.find((t) => t.id === toolId);
    if (!def) {
      throw new Error(`Tool "${toolId}" is not in the built-in catalogue.`);
    }

    const command = this.buildCatalogueCommand(def);
    return {
      planId,
      projectPath: '',
      createdAt: new Date().toISOString(),
      actions: [
        {
          actionId: `${planId}-1`,
          toolId: def.id,
          displayName: def.displayName,
          actionKind: 'install',
          wingetPackageId: def.wingetPackageId,
          targetDescription:
            def.installStrategy === 'npm-global'
              ? '@angular/cli (latest via npm)'
              : `${def.wingetPackageId} (latest via WinGet)`,
          reason,
          command,
          status: 'pending-approval',
          logs: [],
        },
      ],
    };
  }

  private buildAction(
    def: ToolDefinition,
    check: RequirementCheckRow,
    index: number,
  ): PlanAction {
    const actionKind = check.status === 'mismatch' ? 'update' : 'install';
    const command = this.buildCatalogueCommand(def, actionKind);

    return {
      actionId: `act-${index}-${def.id}`,
      toolId: def.id,
      displayName: def.displayName,
      actionKind,
      wingetPackageId: def.wingetPackageId,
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
  ): PlanCommand {
    if (def.installStrategy === 'npm-global' && def.installArgs) {
      return {
        runner: 'npm',
        executable: 'npm',
        args: [...def.installArgs],
      };
    }

    const verb = actionKind === 'update' ? 'upgrade' : 'install';
    return {
      runner: 'winget',
      executable: 'winget',
      args: [
        verb,
        '--id',
        def.wingetPackageId,
        '--exact',
        '--accept-source-agreements',
        '--accept-package-agreements',
      ],
    };
  }
}
