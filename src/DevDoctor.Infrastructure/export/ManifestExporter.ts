import {
  BUILTIN_TOOL_CATALOGUE,
  type DependencyAnalysisReport,
  type DetectionResult,
  type EnvironmentHealthReport,
  type PathDiagnosticFinding,
  type ProfileValidationReport,
  type ProjectAnalysisReport,
} from '../../DevDoctor.Core/index.ts';

export interface TeamManifest {
  readonly schemaVersion: '1.0';
  readonly generatedAt: string;
  readonly projectName: string | null;
  readonly projectPath: string | null;
  readonly tools: ReadonlyArray<{
    readonly toolId: string;
    readonly displayName: string;
    readonly wingetPackageId: string;
    readonly detectedVersion: string | null;
    readonly requiredExpression: string | null;
  }>;
}

export interface FullDiagnosticReport {
  readonly schemaVersion: '1.0';
  readonly generatedAt: string;
  readonly detections: readonly DetectionResult[];
  readonly pathFindings: readonly PathDiagnosticFinding[];
  readonly health: EnvironmentHealthReport | null;
  readonly projectReport: ProjectAnalysisReport | null;
  readonly dependencyReport: DependencyAnalysisReport | null;
  readonly profileReport: ProfileValidationReport | null;
}

export function exportWinGetConfigurationYaml(
  detections: readonly DetectionResult[],
  projectReport?: ProjectAnalysisReport | null,
): string {
  const requiredIds = new Set(
    (projectReport?.requirements ?? []).map((r) => r.toolId),
  );

  const selectedTools = BUILTIN_TOOL_CATALOGUE.filter((def) => {
    if (def.installStrategy === 'npm-global') {
      return false;
    }
    if (requiredIds.size > 0) {
      return requiredIds.has(def.id);
    }
    const found = detections.find((d) => d.toolId === def.id);
    return found?.status === 'installed' || def.id === 'git' || def.id === 'nodejs' || def.id === 'dotnet';
  });

  const seenPkgIds = new Set<string>();
  const resources: string[] = [];

  for (const def of selectedTools) {
    if (seenPkgIds.has(def.wingetPackageId)) {
      continue;
    }
    seenPkgIds.add(def.wingetPackageId);
    resources.push(
      [
        '    - resource: Microsoft.WinGet.DSC/WinGetPackage',
        `      id: ${def.id}`,
        '      directives:',
        `        description: Install ${def.displayName}`,
        '      settings:',
        `        id: ${def.wingetPackageId}`,
        '        source: winget',
      ].join('\n'),
    );
  }

  return [
    '# yaml-language-server: $schema=https://aka.ms/configuration-dsc-schema/0.2',
    'properties:',
    '  configurationVersion: 0.2.0',
    '  resources:',
    ...resources,
    '',
  ].join('\n');
}

export function exportTeamManifest(
  detections: readonly DetectionResult[],
  projectReport?: ProjectAnalysisReport | null,
): TeamManifest {
  const tools = BUILTIN_TOOL_CATALOGUE.map((def) => {
    const det = detections.find((d) => d.toolId === def.id);
    const req = projectReport?.requirements.find((r) => r.toolId === def.id);
    return {
      toolId: def.id,
      displayName: def.displayName,
      wingetPackageId: def.wingetPackageId,
      detectedVersion: det?.activeVersion ?? det?.versions[0]?.version ?? null,
      requiredExpression: req?.requiredExpression ?? null,
    };
  });

  return {
    schemaVersion: '1.0',
    generatedAt: new Date().toISOString(),
    projectName: projectReport?.projectName ?? null,
    projectPath: projectReport?.projectPath ?? null,
    tools,
  };
}

export function exportJsonDiagnosticReport(input: {
  detections: readonly DetectionResult[];
  pathFindings?: readonly PathDiagnosticFinding[];
  health?: EnvironmentHealthReport | null;
  projectReport?: ProjectAnalysisReport | null;
  dependencyReport?: DependencyAnalysisReport | null;
  profileReport?: ProfileValidationReport | null;
}): FullDiagnosticReport {
  return {
    schemaVersion: '1.0',
    generatedAt: new Date().toISOString(),
    detections: input.detections,
    pathFindings: input.pathFindings ?? [],
    health: input.health ?? null,
    projectReport: input.projectReport ?? null,
    dependencyReport: input.dependencyReport ?? null,
    profileReport: input.profileReport ?? null,
  };
}

export function exportMarkdownDiagnosticReport(input: {
  detections: readonly DetectionResult[];
  pathFindings?: readonly PathDiagnosticFinding[];
  health?: EnvironmentHealthReport | null;
  projectReport?: ProjectAnalysisReport | null;
  dependencyReport?: DependencyAnalysisReport | null;
  profileReport?: ProfileValidationReport | null;
}): string {
  const lines: string[] = [
    '# Dev Doctor Environment Report',
    '',
    `Generated: ${new Date().toISOString()}`,
    '',
    '## Installed Tool Inventory',
    '',
    '| Tool | Status | Active Version | Health | Install Source | Active Path |',
    '| --- | --- | --- | --- | --- | --- |',
  ];

  for (const det of input.detections) {
    lines.push(
      `| ${det.displayName} | ${det.status} | ${det.activeVersion ?? det.versions[0]?.version ?? '—'} | ${det.runtimeHealth ?? 'unknown'} | ${det.installSource ?? '—'} | ${det.activePath ?? '—'} |`,
    );
  }

  if (input.health) {
    lines.push('', `## Operational Health (${input.health.overallStatus.toUpperCase()})`, '');
    for (const check of input.health.checks) {
      lines.push(`- **${check.title}** [${check.status}]: ${check.summary}`);
    }
  }

  if (input.pathFindings && input.pathFindings.length > 0) {
    lines.push('', '## PATH Diagnostics', '');
    for (const f of input.pathFindings) {
      lines.push(`- [${f.severity.toUpperCase()}] \`${f.code}\`: ${f.message}`);
    }
  }

  if (input.projectReport) {
    lines.push(
      '',
      `## Project Doctor: ${input.projectReport.projectName} (${input.projectReport.ready ? 'READY' : 'ACTION REQUIRED'})`,
      '',
      `Technologies: ${input.projectReport.technologies.join(', ') || 'None detected'}`,
      '',
    );
    if (input.projectReport.checks.length > 0) {
      lines.push('| Tool | Source | Required | Installed | Status | Resolution |');
      lines.push('| --- | --- | --- | --- | --- | --- |');
      for (const c of input.projectReport.checks) {
        lines.push(
          `| ${c.requirement.displayName} | ${c.requirement.sourceFile} | ${c.requirement.requiredExpression} | ${c.installedVersion ?? '—'} | ${c.status} | ${c.suggestedResolution ?? '—'} |`,
        );
      }
    }
  }

  if (input.dependencyReport) {
    const dep = input.dependencyReport;
    lines.push(
      '',
      `## Project Dependencies & Security Audit: ${dep.projectName}`,
      '',
      `- Total Dependencies: ${dep.summary.total} (${dep.summary.direct} direct, ${dep.summary.transitive} transitive)`,
      `- Outdated: ${dep.summary.outdated} (${dep.summary.majorUpdates} major, ${dep.summary.minorUpdates} minor, ${dep.summary.patchUpdates} patch)`,
      `- Deprecated: ${dep.summary.deprecated}`,
      `- Security Audit Status: ${dep.auditStatus} — ${dep.auditSummary}`,
      '',
    );
    if (dep.recommendations.length > 0) {
      lines.push('### Dependency Recommendations', '');
      for (const rec of dep.recommendations) {
        lines.push(`- **${rec.packageName}** [${rec.category}]: ${rec.explanation} — \`${rec.command}\``);
      }
    }
  }

  if (input.profileReport) {
    lines.push(
      '',
      `## Profile Check: ${input.profileReport.profile.name} (${input.profileReport.ready ? 'READY' : 'INCOMPLETE'})`,
      '',
    );
    for (const c of input.profileReport.checks) {
      lines.push(
        `- **${c.displayName}** (${c.rule.required ? 'Required' : 'Optional'}): ${c.status} — ${c.summary}`,
      );
    }
  }

  lines.push('');
  return lines.join('\n');
}
