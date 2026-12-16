import {
  BUILTIN_TOOL_CATALOGUE,
  type DetectionResult,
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
