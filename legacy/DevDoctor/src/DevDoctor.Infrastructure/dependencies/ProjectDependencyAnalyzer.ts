import {
  ManifestDependencyParser,
  RecommendationEngine,
  buildDependencySummary,
  buildNormalizedInventory,
  type DependencyAnalysisReport,
  type Ecosystem,
  type IFileSystem,
} from '../../DevDoctor.Core/index.ts';
import type {PackageMetadataService} from './PackageMetadataService.ts';
import type {SecurityAuditService} from './SecurityAuditService.ts';

const MAX_METADATA_PACKAGES = 80;

export class ProjectDependencyAnalyzer {
  private readonly fs: IFileSystem;
  private readonly platform: string;
  private readonly metadataService: PackageMetadataService;
  private readonly auditService: SecurityAuditService;

  constructor(
    fs: IFileSystem,
    platform: string,
    metadataService: PackageMetadataService,
    auditService: SecurityAuditService,
  ) {
    this.fs = fs;
    this.platform = platform;
    this.metadataService = metadataService;
    this.auditService = auditService;
  }

  async analyze(
    projectFolder: string,
    options: {offline?: boolean; forceRefresh?: boolean} = {},
  ): Promise<DependencyAnalysisReport> {
    const parser = new ManifestDependencyParser(this.fs, this.platform);
    const context = await parser.parseProject(projectFolder);
    const warnings = [...context.warnings];

    if (context.missingLockfiles.length > 0) {
      warnings.push(
        `Missing lockfile(s): ${context.missingLockfiles.join(', ')}. Transitive versions and full security coverage may be incomplete.`,
      );
    }

    // Prioritize all direct dependencies first, then transitive up to cap
    const requests: Array<{ecosystem: Ecosystem; name: string}> = [];
    const seenKeys = new Set<string>();
    const addReq = (ecosystem: Ecosystem, name: string) => {
      const key = `${ecosystem}:${name.toLowerCase()}`;
      if (!seenKeys.has(key)) {
        seenKeys.add(key);
        requests.push({ecosystem, name});
      }
    };

    for (const d of context.manifestDependencies) {
      addReq(d.ecosystem, d.name);
    }
    for (const l of context.lockfileEntries) {
      if (l.classification === 'direct') addReq(l.ecosystem, l.name);
    }
    for (const l of context.lockfileEntries) {
      if (requests.length >= MAX_METADATA_PACKAGES) break;
      addReq(l.ecosystem, l.name);
    }

    if (seenKeys.size > MAX_METADATA_PACKAGES) {
      warnings.push(
        `Package registry metadata lookups were capped at ${MAX_METADATA_PACKAGES} packages (${seenKeys.size} total discovered).`,
      );
    }

    const metadataMap = await this.metadataService.getBatchMetadata(requests, {
      offline: options.offline,
      forceRefresh: options.forceRefresh,
    });

    const dependencies = buildNormalizedInventory(context, metadataMap);

    const hasNodeLockfile = context.detectedLockfiles.some(
      (l) => !l.toLowerCase().endsWith('packages.lock.json'),
    );
    const hasDotnetLockfile = context.detectedLockfiles.some((l) =>
      l.toLowerCase().endsWith('packages.lock.json'),
    );

    const auditResult = await this.auditService.audit({
      dependencies,
      missingLockfiles: context.missingLockfiles,
      offline: Boolean(options.offline),
      projectFolder: context.projectPath,
      platform: this.platform,
      hasNodeLockfile,
      hasDotnetLockfile,
      nodeAuditScopes: context.nodeAuditScopes,
      dotnetAuditTargets: context.dotnetAuditTargets,
    });
    warnings.push(...auditResult.warnings);

    const recommendations = new RecommendationEngine().generateRecommendations({
      dependencies,
      vulnerabilities: auditResult.findings,
      missingLockfiles: context.missingLockfiles,
      packageManagers: context.packageManagers,
    });

    const summary = buildDependencySummary(dependencies, auditResult.findings);

    return {
      projectPath: context.projectPath,
      projectName: context.projectName,
      analyzedAt: new Date().toISOString(),
      offline: Boolean(options.offline),
      packageManagers: context.packageManagers,
      detectedManifests: context.detectedManifests,
      detectedLockfiles: context.detectedLockfiles,
      missingLockfiles: context.missingLockfiles,
      dependencies,
      vulnerabilities: auditResult.findings,
      auditStatus: auditResult.status,
      auditSummary: auditResult.summary,
      auditTimestamp: auditResult.scannedAt,
      auditSources: auditResult.sources,
      recommendations,
      warnings,
      summary,
    };
  }
}
