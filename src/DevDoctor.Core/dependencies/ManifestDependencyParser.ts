import type {IFileSystem} from '../abstractions/EnvironmentAbstractions.ts';
import {joinPath, normalizePathSeparators} from '../detection/PathResolver.ts';
import type {
  DependencyClassification,
  DependencyScope,
  DotnetAuditTarget,
  NodeAuditScope,
  PackageManagerKind,
  ParsedLockfileEntry,
  ParsedManifestDependency,
  ProjectDependencyContext,
} from './DependencyModels.ts';

const SKIP_DIRS = new Set([
  'node_modules',
  '.git',
  'bin',
  'obj',
  'dist',
  '.angular',
  '.vs',
  '.next',
  '.venv',
  'venv',
  '__pycache__',
  'target',
  '.gradle',
]);

const MAX_TRAVERSAL_DEPTH = 3;
const MAX_MANIFEST_SIZE_BYTES = 512 * 1024;
const MAX_LOCKFILE_SIZE_BYTES = 8 * 1024 * 1024;
const MAX_FILES = 200;

interface DiscoveredFile {
  readonly fileName: string;
  readonly relativePath: string;
  readonly fullPath: string;
  readonly directoryRel: string;
  readonly isLockfile: boolean;
}

interface ParsedPackageJsonRecord {
  readonly file: DiscoveredFile;
  readonly explicitPm: PackageManagerKind | null;
  readonly workspaceGlobs: readonly string[];
  readonly nodeEngine: string | null;
  readonly deps: ParsedManifestDependency[];
}

interface LockfilePreScan {
  readonly file: DiscoveredFile;
  readonly kind: PackageManagerKind;
  readonly content: string;
  readonly workspaceMembers: ReadonlySet<string>;
}

interface DotNetPropsScope {
  readonly dirRel: string;
  readonly properties: Map<string, string>;
  readonly tfms: string[];
  readonly hasUnresolvedTfm: boolean;
  readonly centralManagement: boolean | null;
  readonly deps: ParsedManifestDependency[];
}

interface DotNetCpmScope {
  readonly dirRel: string;
  readonly sourceFile: string;
  readonly enabled: boolean | null;
  readonly versions: Map<string, {version: string | null; unresolvedExpr: string | null; conditional: boolean}>;
  readonly globalRefs: ParsedManifestDependency[];
}

export class ManifestDependencyParser {
  private readonly fs: IFileSystem;
  private readonly platform: string;

  constructor(fs: IFileSystem, platform = 'win32') {
    this.fs = fs;
    this.platform = platform;
  }

  async parseProject(projectFolder: string): Promise<ProjectDependencyContext> {
    const normalizedRoot = normalizePathSeparators(projectFolder, this.platform);
    if (!(await this.fs.isDirectory(normalizedRoot))) {
      throw new Error(`Project folder does not exist: ${normalizedRoot}`);
    }

    const warnings: string[] = [];
    const files = await this.discoverProjectFiles(normalizedRoot, warnings);

    const detectedManifests: string[] = [];
    const detectedLockfiles: string[] = [];
    const missingLockfiles: string[] = [];
    const packageManagersSet = new Set<PackageManagerKind>();

    let nodeEngineConstraint: string | null = null;
    const dotnetTfmSet = new Set<string>();

    const manifestDependencies: ParsedManifestDependency[] = [];
    const lockfileEntries: ParsedLockfileEntry[] = [];

    // Node.js pre-scan structures
    const packageJsonRecords: ParsedPackageJsonRecord[] = [];
    const pnpmWorkspaceGlobsByDir = new Map<string, string[]>();
    const nodeVersionFileByDir = new Map<string, string>();
    const nodeLockfileScans: LockfilePreScan[] = [];
    const nodeLockfilesByDir = new Map<string, LockfilePreScan[]>();

    // .NET structures
    const buildPropsFiles: Array<{file: DiscoveredFile; content: string}> = [];
    const packagePropsFiles: Array<{file: DiscoveredFile; content: string}> = [];
    const dotnetProjFiles: Array<{file: DiscoveredFile; content: string}> = [];
    const slnFiles: Array<{file: DiscoveredFile; content: string}> = [];
    const dotnetLockfileFiles: Array<{file: DiscoveredFile; content: string}> = [];

    // Pass 1: Read manifests and workspace configs
    const orderedManifests = files
      .filter((f) => !f.isLockfile)
      .sort((a, b) => manifestPriority(a.fileName) - manifestPriority(b.fileName));

    for (const file of orderedManifests) {
      const size = await this.fs.getFileSize(file.fullPath);
      if (size !== null && size > MAX_MANIFEST_SIZE_BYTES) {
        warnings.push(
          `Skipped manifest ${file.relativePath} (${Math.round(size / 1024)} KB exceeds ${MAX_MANIFEST_SIZE_BYTES / 1024} KB limit).`,
        );
        continue;
      }

      const content = await this.fs.readTextFile(file.fullPath);
      if (content === null) {
        warnings.push(`Could not read manifest ${file.relativePath}.`);
        continue;
      }

      detectedManifests.push(file.relativePath);
      const lower = file.fileName.toLowerCase();

      if (lower === 'package.json') {
        const parsed = this.parsePackageJson(file, content, warnings);
        packageJsonRecords.push(parsed);
      } else if (lower === 'pnpm-workspace.yaml') {
        const globs = parsePnpmWorkspaceYaml(content);
        if (globs.length > 0) {
          pnpmWorkspaceGlobsByDir.set(file.directoryRel, globs);
        }
      } else if (lower === 'directory.packages.props') {
        packageManagersSet.add('nuget');
        packagePropsFiles.push({file, content});
      } else if (lower === 'directory.build.props') {
        packageManagersSet.add('nuget');
        buildPropsFiles.push({file, content});
      } else if (lower.endsWith('.csproj') || lower.endsWith('.fsproj')) {
        packageManagersSet.add('nuget');
        dotnetProjFiles.push({file, content});
      } else if (lower.endsWith('.sln')) {
        packageManagersSet.add('nuget');
        slnFiles.push({file, content});
      } else if (lower === '.nvmrc' || lower === '.node-version') {
        const line = content
          .split(/\r?\n/)
          .map((l) => l.trim())
          .find((l) => l.length > 0 && !l.startsWith('#'));
        if (line && !nodeVersionFileByDir.has(file.directoryRel)) {
          nodeVersionFileByDir.set(file.directoryRel, line);
        }
      }
    }

    // Pass 2: Read lockfiles (pre-scan Node lockfiles so packageManager + workspaces can be resolved before emitting entries)
    const lockfiles = files.filter((f) => f.isLockfile);
    for (const file of lockfiles) {
      const size = await this.fs.getFileSize(file.fullPath);
      if (size !== null && size > MAX_LOCKFILE_SIZE_BYTES) {
        warnings.push(
          `Skipped lockfile ${file.relativePath} (${Math.round(size / 1024)} KB exceeds ${MAX_LOCKFILE_SIZE_BYTES / (1024 * 1024)} MB limit).`,
        );
        continue;
      }

      const content = await this.fs.readTextFile(file.fullPath);
      if (content === null) {
        warnings.push(`Could not read lockfile ${file.relativePath}.`);
        continue;
      }

      detectedLockfiles.push(file.relativePath);
      const lower = file.fileName.toLowerCase();

      if (lower === 'package-lock.json') {
        packageManagersSet.add('npm');
        const scan: LockfilePreScan = {
          file,
          kind: 'npm',
          content,
          workspaceMembers: extractPackageLockWorkspaceMembers(file.directoryRel, content),
        };
        nodeLockfileScans.push(scan);
        const list = nodeLockfilesByDir.get(file.directoryRel) ?? [];
        list.push(scan);
        nodeLockfilesByDir.set(file.directoryRel, list);
      } else if (lower === 'pnpm-lock.yaml') {
        packageManagersSet.add('pnpm');
        const scan: LockfilePreScan = {
          file,
          kind: 'pnpm',
          content,
          workspaceMembers: extractPnpmLockImporters(file.directoryRel, content),
        };
        nodeLockfileScans.push(scan);
        const list = nodeLockfilesByDir.get(file.directoryRel) ?? [];
        list.push(scan);
        nodeLockfilesByDir.set(file.directoryRel, list);
      } else if (lower === 'yarn.lock') {
        packageManagersSet.add('yarn');
        const scan: LockfilePreScan = {
          file,
          kind: 'yarn',
          content,
          workspaceMembers: new Set<string>(),
        };
        nodeLockfileScans.push(scan);
        const list = nodeLockfilesByDir.get(file.directoryRel) ?? [];
        list.push(scan);
        nodeLockfilesByDir.set(file.directoryRel, list);
      } else if (lower === 'packages.lock.json') {
        packageManagersSet.add('nuget');
        dotnetLockfileFiles.push({file, content});
      }
    }

    // Warn when a directory contains multiple competing Node lockfiles
    for (const [dirRel, scans] of nodeLockfilesByDir.entries()) {
      if (scans.length > 1) {
        const names = scans.map((s) => s.file.fileName).join(', ');
        warnings.push(
          `Multiple Node.js lockfiles detected in ${dirRel || 'project root'} (${names}); prefer keeping a single package manager lockfile.`,
        );
      }
    }

    // Resolve workspace relationships & package manager per Node manifest directory
    const pkgRecordByDir = new Map<string, ParsedPackageJsonRecord>();
    for (const rec of packageJsonRecords) {
      pkgRecordByDir.set(rec.file.directoryRel, rec);
    }

    const nodeResolutionByDir = new Map<
      string,
      {
        packageManager: PackageManagerKind;
        workspaceRootDir: string;
        isWorkspaceMember: boolean;
      }
    >();

    // Helper: pick lockfile PM for a directory
    const getLocalLockfilePm = (dirRel: string): PackageManagerKind | null => {
      const scans = nodeLockfilesByDir.get(dirRel);
      if (!scans || scans.length === 0) return null;
      const pkg = pkgRecordByDir.get(dirRel);
      if (pkg?.explicitPm) {
        const matching = scans.find((s) => s.kind === pkg.explicitPm);
        if (matching) return matching.kind;
      }
      if (scans.some((s) => s.kind === 'pnpm')) return 'pnpm';
      if (scans.some((s) => s.kind === 'yarn')) return 'yarn';
      if (scans.some((s) => s.kind === 'npm')) return 'npm';
      return null;
    };

    // Helper: check if candidateDir is a workspace member of ancestorDir
    const isWorkspaceMemberOf = (ancestorDir: string, candidateDir: string): boolean => {
      if (ancestorDir === candidateDir) return false;
      const relFromAnc = toRelativeSubdir(ancestorDir, candidateDir);
      if (relFromAnc === null) return false;

      const ancPkg = pkgRecordByDir.get(ancestorDir);
      if (ancPkg && ancPkg.workspaceGlobs.length > 0) {
        if (matchesWorkspaceGlobs(relFromAnc, ancPkg.workspaceGlobs)) {
          return true;
        }
      }
      const pnpmGlobs = pnpmWorkspaceGlobsByDir.get(ancestorDir);
      if (pnpmGlobs && pnpmGlobs.length > 0) {
        if (matchesWorkspaceGlobs(relFromAnc, pnpmGlobs)) {
          return true;
        }
      }
      const ancLocks = nodeLockfilesByDir.get(ancestorDir) ?? [];
      for (const lock of ancLocks) {
        if (lock.workspaceMembers.has(candidateDir)) {
          return true;
        }
      }
      return false;
    };

    const resolveDirPm = (dirRel: string): PackageManagerKind => {
      const pkg = pkgRecordByDir.get(dirRel);
      const localLockPm = getLocalLockfilePm(dirRel);
      if (pkg?.explicitPm) {
        if (localLockPm && localLockPm !== pkg.explicitPm) {
          warnings.push(
            `Manifest ${pkg.file.relativePath} declares packageManager "${pkg.explicitPm}", which differs from lockfile in ${dirRel || 'project root'}.`,
          );
        }
        return pkg.explicitPm;
      }
      if (localLockPm) {
        return localLockPm;
      }
      if (pnpmWorkspaceGlobsByDir.has(dirRel)) {
        return 'pnpm';
      }
      return 'npm';
    };

    for (const rec of packageJsonRecords) {
      const dirRel = rec.file.directoryRel;
      const hasOwnLockfile = nodeLockfilesByDir.has(dirRel);

      if (hasOwnLockfile) {
        const pm = resolveDirPm(dirRel);
        nodeResolutionByDir.set(dirRel, {
          packageManager: pm,
          workspaceRootDir: dirRel,
          isWorkspaceMember: false,
        });
        continue;
      }

      // Check ancestor directories (nearest first) for an established workspace relationship
      let governingAncestor: string | null = null;
      for (const anc of listAncestorDirs(dirRel)) {
        if (anc === dirRel) continue;
        if (isWorkspaceMemberOf(anc, dirRel)) {
          governingAncestor = anc;
          break;
        }
      }

      if (governingAncestor !== null) {
        const ancPm = resolveDirPm(governingAncestor);
        const pm = rec.explicitPm ?? ancPm;
        nodeResolutionByDir.set(dirRel, {
          packageManager: pm,
          workspaceRootDir: governingAncestor,
          isWorkspaceMember: true,
        });
      } else {
        const pm = resolveDirPm(dirRel);
        nodeResolutionByDir.set(dirRel, {
          packageManager: pm,
          workspaceRootDir: dirRel,
          isWorkspaceMember: false,
        });
      }
    }

    // Compute scoped Node.js engine constraints per directory (inheriting ONLY for verified workspace members)
    const nodeEngineConstraintsByDir: Record<string, string> = {};
    const allNodeDirs = new Set<string>([
      ...pkgRecordByDir.keys(),
      ...nodeVersionFileByDir.keys(),
      ...nodeResolutionByDir.keys(),
    ]);
    for (const dirRel of allNodeDirs) {
      const pkg = pkgRecordByDir.get(dirRel);
      const res = nodeResolutionByDir.get(dirRel);
      let constraint = pkg?.nodeEngine ?? nodeVersionFileByDir.get(dirRel) ?? null;
      if (!constraint && res?.isWorkspaceMember) {
        const govPkg = pkgRecordByDir.get(res.workspaceRootDir);
        constraint =
          govPkg?.nodeEngine ?? nodeVersionFileByDir.get(res.workspaceRootDir) ?? null;
      }
      if (constraint) {
        nodeEngineConstraintsByDir[dirRel] = constraint;
      }
    }
    const distinctNodeConstraints = new Set(Object.values(nodeEngineConstraintsByDir));
    nodeEngineConstraint =
      nodeEngineConstraintsByDir[''] ??
      (distinctNodeConstraints.size === 1 ? [...distinctNodeConstraints][0]! : null);

    // Emit Node manifest dependencies with accurate resolved packageManager, workspaceRootDir & nodeEngineConstraint
    const nodeManifestDirsWithDeps = new Set<string>();
    for (const rec of packageJsonRecords) {
      const dirRel = rec.file.directoryRel;
      const res = nodeResolutionByDir.get(dirRel)!;
      if (rec.explicitPm || rec.deps.length > 0) {
        packageManagersSet.add(res.packageManager);
      }
      if (rec.deps.length > 0) {
        nodeManifestDirsWithDeps.add(dirRel);
      }
      const scopedEngine = nodeEngineConstraintsByDir[dirRel] ?? null;
      for (const dep of rec.deps) {
        manifestDependencies.push({
          ...dep,
          packageManager: res.packageManager,
          manifestDir: dirRel,
          workspaceRootDir: res.workspaceRootDir,
          nodeEngineConstraint: scopedEngine,
        });
      }
    }

    // Build scoped direct-dependency lookup per workspaceDir & per lockfileDir
    const directScopesByWorkspaceDir = new Map<string, Map<string, DependencyScope>>();
    const directScopesByLockfileDir = new Map<string, Map<string, DependencyScope>>();
    for (const dep of manifestDependencies) {
      if (dep.ecosystem !== 'nodejs') continue;
      const mDir = dep.manifestDir ?? '';
      const wDir = dep.workspaceRootDir ?? mDir;

      const wsMap = directScopesByWorkspaceDir.get(mDir) ?? new Map<string, DependencyScope>();
      wsMap.set(dep.name.toLowerCase(), dep.scope);
      directScopesByWorkspaceDir.set(mDir, wsMap);

      const lockMap = directScopesByLockfileDir.get(wDir) ?? new Map<string, DependencyScope>();
      if (!lockMap.has(dep.name.toLowerCase()) || dep.scope === 'production') {
        lockMap.set(dep.name.toLowerCase(), dep.scope);
      }
      directScopesByLockfileDir.set(wDir, lockMap);
    }

    // Parse Node lockfiles using scoped direct dependency maps
    for (const scan of nodeLockfileScans) {
      const lockDir = scan.file.directoryRel;
      const scopedMap =
        directScopesByLockfileDir.get(lockDir) ??
        directScopesByWorkspaceDir.get(lockDir) ??
        new Map<string, DependencyScope>();

      if (scan.kind === 'npm') {
        lockfileEntries.push(
          ...this.parsePackageLockJson(
            scan.file,
            scan.content,
            directScopesByWorkspaceDir,
            scopedMap,
            warnings,
          ),
        );
      } else if (scan.kind === 'pnpm') {
        lockfileEntries.push(
          ...this.parsePnpmLockYaml(
            scan.file,
            scan.content,
            directScopesByWorkspaceDir,
            scopedMap,
            warnings,
          ),
        );
      } else if (scan.kind === 'yarn') {
        lockfileEntries.push(
          ...this.parseYarnLock(
            scan.file,
            scan.content,
            scopedMap,
            warnings,
          ),
        );
      }
    }

    // Check missing Node lockfiles per governing directory & build NodeAuditScopes
    const missingNodeLockSet = new Set<string>();
    const nodeAuditScopes: NodeAuditScope[] = [];
    const seenAuditDirs = new Set<string>();

    const allNodeScopeDirs = new Set<string>();
    for (const dirRel of nodeManifestDirsWithDeps) {
      const govDir = nodeResolutionByDir.get(dirRel)?.workspaceRootDir ?? dirRel;
      allNodeScopeDirs.add(govDir);
    }
    for (const lockDir of nodeLockfilesByDir.keys()) {
      allNodeScopeDirs.add(lockDir);
    }

    for (const scopeDir of [...allNodeScopeDirs].sort()) {
      if (seenAuditDirs.has(scopeDir)) continue;
      seenAuditDirs.add(scopeDir);

      const res = nodeResolutionByDir.get(scopeDir);
      const pm = res?.packageManager ?? resolveDirPm(scopeDir);
      const lockScans = nodeLockfilesByDir.get(scopeDir) ?? [];
      const matchingScan =
        lockScans.find((s) => s.kind === pm) ?? lockScans[0] ?? null;

      if (!matchingScan && nodeManifestDirsWithDeps.size > 0) {
        const expectedLockName =
          pm === 'pnpm'
            ? 'pnpm-lock.yaml'
            : pm === 'yarn'
              ? 'yarn.lock'
              : 'package-lock.json';
        const missingRel = scopeDir
          ? `${scopeDir}/${expectedLockName}`
          : expectedLockName;
        if (!missingNodeLockSet.has(missingRel)) {
          missingNodeLockSet.add(missingRel);
          missingLockfiles.push(missingRel);
        }
      }

      nodeAuditScopes.push({
        directoryRel: scopeDir,
        packageManager: pm,
        hasLockfile: Boolean(matchingScan),
        lockfilePath: matchingScan?.file.relativePath ?? null,
      });
    }

    // Pass 3: .NET MSBuild props & project files (directory-scoped + static <Import>)
    const buildPropsByDir = new Map<string, DotNetPropsScope>();
    for (const item of buildPropsFiles) {
      const parsed = await this.parseDotNetXmlWithImports(
        normalizedRoot,
        item.file.relativePath,
        item.file.directoryRel,
        item.content,
        new Map(),
        warnings,
        new Set([item.file.relativePath]),
      );
      buildPropsByDir.set(item.file.directoryRel, parsed);
      for (const tfm of parsed.tfms) dotnetTfmSet.add(tfm);
      manifestDependencies.push(...parsed.deps);
    }

    const packagePropsByDir = new Map<string, DotNetCpmScope>();
    for (const item of packagePropsFiles) {
      const inheritedProps = this.findNearestBuildProps(item.file.directoryRel, buildPropsByDir);
      const cpm = await this.parseDirectoryPackagesProps(
        normalizedRoot,
        item.file,
        item.content,
        inheritedProps?.properties ?? new Map(),
        warnings,
      );
      packagePropsByDir.set(item.file.directoryRel, cpm);
      manifestDependencies.push(...cpm.globalRefs);
    }

    const dotnetProjectFiles: Array<{
      relativePath: string;
      dirRel: string;
      hasPackages: boolean;
    }> = [];

    for (const item of dotnetProjFiles) {
      const inheritedBuildProps = this.findNearestBuildProps(item.file.directoryRel, buildPropsByDir);
      const inheritedCpm = this.findNearestPackagesProps(item.file.directoryRel, packagePropsByDir);

      const proj = await this.parseDotNetXmlWithImports(
        normalizedRoot,
        item.file.relativePath,
        item.file.directoryRel,
        item.content,
        inheritedBuildProps?.properties ?? new Map(),
        warnings,
        new Set([item.file.relativePath]),
      );

      const effectiveTfms =
        proj.tfms.length > 0
          ? proj.tfms
          : inheritedBuildProps?.tfms ?? [];
      const effectiveHasUnresolvedTfm =
        proj.hasUnresolvedTfm ||
        (proj.tfms.length === 0 && Boolean(inheritedBuildProps?.hasUnresolvedTfm));

      for (const tfm of effectiveTfms) dotnetTfmSet.add(tfm);

      const cpmActive =
        proj.centralManagement !== false &&
        Boolean(inheritedCpm && inheritedCpm.enabled !== false);

      const resolvedDeps: ParsedManifestDependency[] = [];
      for (const dep of proj.deps) {
        let finalDep = {
          ...dep,
          manifestDir: item.file.directoryRel,
          workspaceRootDir: item.file.directoryRel,
          targetFrameworks:
            effectiveTfms.length > 0
              ? effectiveTfms
              : effectiveHasUnresolvedTfm
                ? ['$(UNRESOLVED_TARGET_FRAMEWORK)']
                : [],
        };

        if (
          !finalDep.declaredVersion &&
          !finalDep.unresolvedVersionExpression &&
          cpmActive &&
          inheritedCpm
        ) {
          const cpmEntry = inheritedCpm.versions.get(finalDep.name.toLowerCase());
          if (cpmEntry) {
            finalDep = {
              ...finalDep,
              declaredVersion: cpmEntry.version,
              centrallyManaged: true,
              sourceManifest: `${finalDep.sourceManifest} (${inheritedCpm.sourceFile})`,
              ...(cpmEntry.conditional ? {conditional: true} : {}),
              ...(cpmEntry.unresolvedExpr
                ? {unresolvedVersionExpression: cpmEntry.unresolvedExpr}
                : {}),
            };
          }
        }
        resolvedDeps.push(finalDep);
      }

      manifestDependencies.push(...resolvedDeps);
      dotnetProjectFiles.push({
        relativePath: item.file.relativePath,
        dirRel: item.file.directoryRel,
        hasPackages: resolvedDeps.length > 0,
      });
    }

    // Parse .NET packages.lock.json files scoped to their directory
    const dotnetLockfileDirs = new Set<string>();
    for (const item of dotnetLockfileFiles) {
      dotnetLockfileDirs.add(item.file.directoryRel);
      lockfileEntries.push(
        ...this.parseNuGetPackagesLock(item.file, item.content, warnings),
      );
    }

    for (const proj of dotnetProjectFiles) {
      if (proj.hasPackages && !dotnetLockfileDirs.has(proj.dirRel)) {
        const lockRel = proj.dirRel
          ? `${proj.dirRel}/packages.lock.json`
          : 'packages.lock.json';
        if (!missingLockfiles.includes(lockRel)) {
          missingLockfiles.push(lockRel);
        }
      }
    }

    // Build .NET audit targets covering solution files and any uncovered .csproj/.fsproj files
    const dotnetAuditTargets: DotnetAuditTarget[] = [];
    const coveredBySln = new Set<string>();
    for (const sln of slnFiles) {
      const referenced = parseSolutionProjectPaths(sln.file.directoryRel, sln.content);
      if (referenced.length > 0) {
        for (const refPath of referenced) {
          coveredBySln.add(refPath.toLowerCase());
        }
        dotnetAuditTargets.push({
          target: sln.file.relativePath,
          coveredManifests: referenced,
        });
      }
    }
    for (const proj of [...dotnetProjectFiles].sort((a, b) =>
      a.relativePath.localeCompare(b.relativePath),
    )) {
      if (!coveredBySln.has(proj.relativePath.toLowerCase())) {
        dotnetAuditTargets.push({
          target: proj.relativePath,
          coveredManifests: [proj.relativePath],
        });
      }
    }

    const segments = normalizedRoot.split(/[\\/]+/).filter(Boolean);
    const projectName = segments[segments.length - 1] ?? normalizedRoot;

    return {
      projectPath: normalizedRoot,
      projectName,
      packageManagers: [...packageManagersSet],
      detectedManifests,
      detectedLockfiles,
      missingLockfiles,
      nodeEngineConstraint,
      nodeEngineConstraintsByDir,
      dotnetTargetFrameworks: [...dotnetTfmSet],
      manifestDependencies,
      lockfileEntries,
      nodeAuditScopes,
      dotnetAuditTargets,
      warnings,
    };
  }

  private findNearestBuildProps(
    dirRel: string,
    byDir: Map<string, DotNetPropsScope>,
  ): DotNetPropsScope | null {
    for (const anc of listAncestorDirs(dirRel)) {
      const hit = byDir.get(anc);
      if (hit) return hit;
    }
    return null;
  }

  private findNearestPackagesProps(
    dirRel: string,
    byDir: Map<string, DotNetCpmScope>,
  ): DotNetCpmScope | null {
    for (const anc of listAncestorDirs(dirRel)) {
      const hit = byDir.get(anc);
      if (hit) return hit;
    }
    return null;
  }

  private async discoverProjectFiles(
    root: string,
    warnings: string[],
  ): Promise<DiscoveredFile[]> {
    const found: DiscoveredFile[] = [];
    const visitedDirs = new Set<string>();

    const walk = async (dir: string, relPrefix: string, depth: number): Promise<void> => {
      if (depth > MAX_TRAVERSAL_DEPTH || found.length >= MAX_FILES) {
        return;
      }

      const realDir = (await this.fs.realPath?.(dir)) ?? dir;
      if (visitedDirs.has(realDir)) {
        return;
      }
      visitedDirs.add(realDir);

      const entries = await this.fs.readDirectory(dir);
      const sorted = [...entries].sort((a, b) => a.localeCompare(b));

      for (const entry of sorted) {
        if (found.length >= MAX_FILES) {
          warnings.push(`Reached file traversal limit (${MAX_FILES} files).`);
          break;
        }

        const fullPath = joinPath(dir, entry, this.platform);
        const relativePath = relPrefix ? `${relPrefix}/${entry}` : entry;

        const isSymlink = await this.fs.isSymbolicLink?.(fullPath);
        if (isSymlink) {
          warnings.push(`Skipped symbolic link at ${relativePath}.`);
          continue;
        }

        if (await this.fs.isFile(fullPath)) {
          const lower = entry.toLowerCase();
          const isLockfile =
            lower === 'package-lock.json' ||
            lower === 'pnpm-lock.yaml' ||
            lower === 'yarn.lock' ||
            lower === 'packages.lock.json';

          const isManifest =
            lower === 'package.json' ||
            lower === 'pnpm-workspace.yaml' ||
            lower === 'directory.packages.props' ||
            lower === 'directory.build.props' ||
            lower === 'global.json' ||
            lower === '.nvmrc' ||
            lower === '.node-version' ||
            lower.endsWith('.csproj') ||
            lower.endsWith('.fsproj') ||
            lower.endsWith('.sln');

          if (isLockfile || isManifest) {
            found.push({
              fileName: entry,
              relativePath,
              fullPath,
              directoryRel: relPrefix,
              isLockfile,
            });
          }
          continue;
        }

        if (
          depth < MAX_TRAVERSAL_DEPTH &&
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

  private parsePackageJson(
    file: DiscoveredFile,
    content: string,
    warnings: string[],
  ): ParsedPackageJsonRecord {
    try {
      const parsed = JSON.parse(content) as {
        packageManager?: string;
        workspaces?: string[] | {packages?: string[]};
        engines?: {node?: string};
        dependencies?: Record<string, string>;
        devDependencies?: Record<string, string>;
        optionalDependencies?: Record<string, string>;
      };

      let explicitPm: PackageManagerKind | null = null;
      if (typeof parsed.packageManager === 'string') {
        const pmToken = parsed.packageManager.trim().toLowerCase();
        if (pmToken === 'pnpm' || pmToken.startsWith('pnpm@')) explicitPm = 'pnpm';
        else if (pmToken === 'yarn' || pmToken.startsWith('yarn@')) explicitPm = 'yarn';
        else if (pmToken === 'npm' || pmToken.startsWith('npm@')) explicitPm = 'npm';
      }

      const workspaceGlobs: string[] = [];
      if (Array.isArray(parsed.workspaces)) {
        for (const g of parsed.workspaces) {
          if (typeof g === 'string' && g.trim()) workspaceGlobs.push(g.trim());
        }
      } else if (
        parsed.workspaces &&
        typeof parsed.workspaces === 'object' &&
        Array.isArray(parsed.workspaces.packages)
      ) {
        for (const g of parsed.workspaces.packages) {
          if (typeof g === 'string' && g.trim()) workspaceGlobs.push(g.trim());
        }
      }

      const deps: ParsedManifestDependency[] = [];
      const pushDeps = (
        map: Record<string, string> | undefined,
        scope: DependencyScope,
      ) => {
        if (!map || typeof map !== 'object') return;
        for (const [name, version] of Object.entries(map)) {
          if (typeof version !== 'string') continue;
          deps.push({
            ecosystem: 'nodejs',
            packageManager: explicitPm ?? 'npm',
            name,
            declaredVersion: version.trim(),
            scope,
            sourceManifest: file.relativePath,
            manifestDir: file.directoryRel,
          });
        }
      };

      pushDeps(parsed.dependencies, 'production');
      pushDeps(parsed.optionalDependencies, 'production');
      pushDeps(parsed.devDependencies, 'development');

      return {
        file,
        explicitPm,
        workspaceGlobs,
        nodeEngine: parsed.engines?.node?.trim() ?? null,
        deps,
      };
    } catch {
      warnings.push(`Invalid JSON in ${file.relativePath}; Node.js dependencies skipped.`);
      return {
        file,
        explicitPm: null,
        workspaceGlobs: [],
        nodeEngine: null,
        deps: [],
      };
    }
  }

  private async parseDirectoryPackagesProps(
    normalizedRoot: string,
    file: DiscoveredFile,
    content: string,
    inheritedProperties: ReadonlyMap<string, string>,
    warnings: string[],
  ): Promise<DotNetCpmScope> {
    const versions = new Map<
      string,
      {version: string | null; unresolvedExpr: string | null; conditional: boolean}
    >();
    const globalRefs: ParsedManifestDependency[] = [];

    const cleaned = stripXmlComments(content);
    if (!/<Project[\s>]/i.test(cleaned)) {
      warnings.push(`Malformed Directory.Packages.props at ${file.relativePath}.`);
      return {
        dirRel: file.directoryRel,
        sourceFile: file.relativePath,
        enabled: null,
        versions,
        globalRefs,
      };
    }

    const propsScope = await this.parseDotNetXmlWithImports(
      normalizedRoot,
      file.relativePath,
      file.directoryRel,
      content,
      inheritedProperties,
      warnings,
      new Set([file.relativePath]),
    );

    const enabled = propsScope.centralManagement;

    let sawConditionalPkgVersion = false;
    for (const tag of ['PackageVersion', 'GlobalPackageReference'] as const) {
      const entries = extractXmlPackageElements(cleaned, tag);
      for (const entry of entries) {
        if (!entry.include) continue;
        const resolvedInclude = substituteMsBuildProperties(
          entry.include,
          propsScope.properties,
        );
        if (containsUnresolvedMsBuildExpr(resolvedInclude)) {
          warnings.push(
            `Skipped ${tag} with unresolved MSBuild property "${entry.include}" in ${file.relativePath}.`,
          );
          continue;
        }

        const rawVersion = entry.version;
        const subVersion = rawVersion
          ? substituteMsBuildProperties(rawVersion, propsScope.properties)
          : null;
        const isUnresolvedVer = subVersion ? containsUnresolvedMsBuildExpr(subVersion) : false;

        if (isUnresolvedVer && subVersion) {
          warnings.push(
            `Unresolved MSBuild property expression "${subVersion}" for ${resolvedInclude} in ${file.relativePath}; version marked unknown.`,
          );
        }
        if (entry.conditional) {
          sawConditionalPkgVersion = true;
        }

        if (tag === 'PackageVersion') {
          const existing = versions.get(resolvedInclude.toLowerCase());
          const nextVal = isUnresolvedVer ? null : subVersion;
          if (existing && existing.version !== nextVal) {
            warnings.push(
              `Conditional or multiple PackageVersion declarations found for "${resolvedInclude}" in ${file.relativePath}; static XML parsing cannot evaluate MSBuild conditions so version is marked unknown.`,
            );
            versions.set(resolvedInclude.toLowerCase(), {
              version: null,
              unresolvedExpr: null,
              conditional: true,
            });
          } else {
            versions.set(resolvedInclude.toLowerCase(), {
              version: nextVal,
              unresolvedExpr: isUnresolvedVer ? subVersion : null,
              conditional: entry.conditional,
            });
          }
        } else {
          globalRefs.push({
            ecosystem: 'dotnet',
            packageManager: 'nuget',
            name: resolvedInclude,
            declaredVersion: isUnresolvedVer ? null : subVersion,
            scope: 'production',
            sourceManifest: file.relativePath,
            manifestDir: file.directoryRel,
            workspaceRootDir: file.directoryRel,
            centrallyManaged: true,
            ...(entry.conditional ? {conditional: true} : {}),
            ...(isUnresolvedVer ? {unresolvedVersionExpression: subVersion} : {}),
          });
        }
      }
    }

    if (sawConditionalPkgVersion) {
      warnings.push(
        `Manifest ${file.relativePath} contains conditional PackageVersion/GlobalPackageReference elements; static XML parsing cannot evaluate MSBuild Condition expressions.`,
      );
    }

    return {
      dirRel: file.directoryRel,
      sourceFile: file.relativePath,
      enabled,
      versions,
      globalRefs,
    };
  }

  private async parseDotNetXmlWithImports(
    normalizedRoot: string,
    relativePath: string,
    dirRel: string,
    content: string,
    inheritedProperties: ReadonlyMap<string, string>,
    warnings: string[],
    visitedFiles: Set<string>,
  ): Promise<DotNetPropsScope> {
    const cleaned = stripXmlComments(content);
    const properties = new Map<string, string>(inheritedProperties);
    const tfmList: string[] = [];
    let hasUnresolvedTfm = false;
    let centralManagement: boolean | null = null;
    const deps: ParsedManifestDependency[] = [];

    if (!/<Project[\s>]/i.test(cleaned)) {
      warnings.push(`Malformed .NET XML manifest at ${relativePath}.`);
      return {
        dirRel,
        properties,
        tfms: [],
        hasUnresolvedTfm: false,
        centralManagement: null,
        deps: [],
      };
    }

    // Warn on <Choose>/<When> blocks since static parser cannot evaluate MSBuild conditions
    if (/<Choose[\s>]/i.test(cleaned) || /<When\b/i.test(cleaned)) {
      warnings.push(
        `Manifest ${relativePath} uses MSBuild <Choose>/<When> conditional blocks; static XML parsing cannot evaluate MSBuild conditions.`,
      );
    }

    // 1. Extract unconditional scalar properties first (and warn on conditional PropertyGroups)
    const propGroupRegex = /<PropertyGroup\b([^>]*)>([\s\S]*?)<\/PropertyGroup>/gi;
    let pgMatch: RegExpExecArray | null;
    let sawConditionalPropGroup = false;
    const rawTfms: string[] = [];

    while ((pgMatch = propGroupRegex.exec(cleaned)) !== null) {
      const pgAttrs = pgMatch[1] ?? '';
      const pgBody = pgMatch[2] ?? '';
      const pgHasCondition = /\bCondition\s*=/i.test(pgAttrs);
      if (pgHasCondition) {
        sawConditionalPropGroup = true;
      }

      const scalarRegex = /<([A-Za-z_][A-Za-z0-9_.-]*)\b([^>]*)>([^<]*)<\/\1>/g;
      let sMatch: RegExpExecArray | null;
      while ((sMatch = scalarRegex.exec(pgBody)) !== null) {
        const tag = sMatch[1]!;
        const attrs = sMatch[2] ?? '';
        const val = sMatch[3]!.trim();
        const elemHasCondition = /\bCondition\s*=/i.test(attrs);
        if (elemHasCondition) {
          sawConditionalPropGroup = true;
        }

        const isConditional = pgHasCondition || elemHasCondition;
        const lowerTag = tag.toLowerCase();

        if (!isConditional) {
          const resolvedVal = substituteMsBuildProperties(val, properties);
          properties.set(tag, resolvedVal);

          if (lowerTag === 'targetframework' || lowerTag === 'targetframeworks') {
            rawTfms.push(resolvedVal);
          } else if (lowerTag === 'managepackageversionscentrally') {
            if (resolvedVal.toLowerCase() === 'true') centralManagement = true;
            else if (resolvedVal.toLowerCase() === 'false') centralManagement = false;
          }
        }
      }
    }

    if (sawConditionalPropGroup) {
      warnings.push(
        `Manifest ${relativePath} contains conditional <PropertyGroup> or property elements; static XML parsing cannot evaluate MSBuild Condition expressions.`,
      );
    }

    // 2. Follow explicit static <Import Project="..." /> directives inside repo root
    const importRegex = /<Import\b([^>]*?)(?:\/>|>[\s\S]*?<\/Import>)/gi;
    let impMatch: RegExpExecArray | null;
    while ((impMatch = importRegex.exec(cleaned)) !== null) {
      const attrs = impMatch[1] ?? '';
      const projectAttr = readXmlAttr(attrs, 'Project');
      if (!projectAttr) continue;
      const hasCond = /\bCondition\s*=/i.test(attrs);
      if (hasCond) {
        warnings.push(
          `Manifest ${relativePath} contains conditional <Import Project="${projectAttr}" />; MSBuild conditions are not evaluated.`,
        );
        continue;
      }

      const substitutedProj = substituteMsBuildProperties(
        projectAttr.replace(/\$\(MSBuildThisFileDirectory\)/gi, ''),
        properties,
      );

      if (containsUnresolvedMsBuildExpr(substitutedProj)) {
        warnings.push(
          `Manifest ${relativePath} contains dynamic <Import Project="${projectAttr}" />; full MSBuild import evaluation is not supported.`,
        );
        continue;
      }

      const targetRel = resolveRelativeRepoPath(dirRel, substitutedProj);
      if (!targetRel) {
        warnings.push(
          `Manifest ${relativePath} references <Import Project="${projectAttr}" /> outside repository root; skipped.`,
        );
        continue;
      }

      if (visitedFiles.has(targetRel)) {
        continue;
      }
      visitedFiles.add(targetRel);

      const importedFullPath = joinPath(normalizedRoot, targetRel, this.platform);
      if (!(await this.fs.isFile(importedFullPath))) {
        warnings.push(
          `Manifest ${relativePath} references missing <Import Project="${projectAttr}" /> (${targetRel}).`,
        );
        continue;
      }

      const importedContent = await this.fs.readTextFile(importedFullPath);
      if (importedContent !== null) {
        const importedDir = dirnameRel(targetRel);
        const importedScope = await this.parseDotNetXmlWithImports(
          normalizedRoot,
          targetRel,
          importedDir,
          importedContent,
          properties,
          warnings,
          visitedFiles,
        );
        for (const [k, v] of importedScope.properties.entries()) {
          if (!properties.has(k)) {
            properties.set(k, v);
          }
        }
        if (rawTfms.length === 0 && importedScope.tfms.length > 0) {
          tfmList.push(...importedScope.tfms);
        }
        if (importedScope.hasUnresolvedTfm) {
          hasUnresolvedTfm = true;
        }
        if (centralManagement === null && importedScope.centralManagement !== null) {
          centralManagement = importedScope.centralManagement;
        }
        deps.push(...importedScope.deps);
      }
    }

    // Resolve TargetFramework(s) after properties and imports are merged
    for (const raw of rawTfms) {
      const substituted = substituteMsBuildProperties(raw, properties);
      for (const token of substituted.split(';').map((t) => t.trim()).filter(Boolean)) {
        if (containsUnresolvedMsBuildExpr(token)) {
          hasUnresolvedTfm = true;
          warnings.push(
            `Unresolved MSBuild property expression "${token}" in TargetFramework(s) of ${relativePath}; TFM compatibility marked unknown.`,
          );
        } else if (!tfmList.includes(token)) {
          tfmList.push(token);
        }
      }
    }

    // 3. Extract PackageReference elements (detecting conditional attributes / ItemGroups)
    const pkgRefs = extractXmlPackageElements(cleaned, 'PackageReference');
    let sawConditionalPkgRef = false;
    const refsByLowerName = new Map<
      string,
      Array<{
        include: string;
        version: string | null;
        unresolvedExpr: string | null;
        privateAssetsAll: boolean;
        conditional: boolean;
      }>
    >();

    for (const ref of pkgRefs) {
      if (!ref.include) continue;
      const resolvedInclude = substituteMsBuildProperties(ref.include, properties);
      if (containsUnresolvedMsBuildExpr(resolvedInclude)) {
        warnings.push(
          `Skipped PackageReference with unresolved MSBuild expression "${ref.include}" in ${relativePath}.`,
        );
        continue;
      }

      if (ref.conditional) {
        sawConditionalPkgRef = true;
      }

      const rawVersion = ref.versionOverride ?? ref.version;
      const subVersion = rawVersion
        ? substituteMsBuildProperties(rawVersion, properties)
        : null;
      const isUnresolvedVer = subVersion ? containsUnresolvedMsBuildExpr(subVersion) : false;

      if (isUnresolvedVer && subVersion) {
        warnings.push(
          `Unresolved MSBuild property expression "${subVersion}" for PackageReference "${resolvedInclude}" in ${relativePath}; version marked unknown.`,
        );
      }

      const lower = resolvedInclude.toLowerCase();
      const bucket = refsByLowerName.get(lower) ?? [];
      bucket.push({
        include: resolvedInclude,
        version: isUnresolvedVer ? null : subVersion,
        unresolvedExpr: isUnresolvedVer ? subVersion : null,
        privateAssetsAll: ref.privateAssetsAll,
        conditional: ref.conditional,
      });
      refsByLowerName.set(lower, bucket);
    }

    if (sawConditionalPkgRef) {
      warnings.push(
        `Manifest ${relativePath} contains conditional <PackageReference> elements; static XML parsing cannot evaluate MSBuild Condition expressions and includes them conservatively.`,
      );
    }

    for (const [, entries] of refsByLowerName.entries()) {
      const first = entries[0]!;
      if (entries.length === 1) {
        deps.push({
          ecosystem: 'dotnet',
          packageManager: 'nuget',
          name: first.include,
          declaredVersion: first.version,
          scope: first.privateAssetsAll ? 'development' : 'production',
          sourceManifest: relativePath,
          manifestDir: dirRel,
          workspaceRootDir: dirRel,
          centrallyManaged: false,
          targetFrameworks: tfmList,
          ...(first.conditional ? {conditional: true} : {}),
          ...(first.unresolvedExpr ? {unresolvedVersionExpression: first.unresolvedExpr} : {}),
        });
      } else {
        // Multiple (likely conditional) references to same package in one file
        const distinctVersions = new Set(entries.map((e) => e.version ?? ''));
        const hasConflict = distinctVersions.size > 1;
        if (hasConflict) {
          warnings.push(
            `Multiple conditional PackageReference versions found for "${first.include}" in ${relativePath}; declared version marked unknown.`,
          );
        }
        deps.push({
          ecosystem: 'dotnet',
          packageManager: 'nuget',
          name: first.include,
          declaredVersion: hasConflict ? null : first.version,
          scope: entries.every((e) => e.privateAssetsAll) ? 'development' : 'production',
          sourceManifest: relativePath,
          manifestDir: dirRel,
          workspaceRootDir: dirRel,
          centrallyManaged: false,
          targetFrameworks: tfmList,
          conditional: true,
          ...(first.unresolvedExpr ? {unresolvedVersionExpression: first.unresolvedExpr} : {}),
        });
      }
    }

    return {
      dirRel,
      properties,
      tfms: tfmList,
      hasUnresolvedTfm,
      centralManagement,
      deps,
    };
  }

  private parsePackageLockJson(
    file: DiscoveredFile,
    content: string,
    directScopesByWorkspaceDir: ReadonlyMap<string, ReadonlyMap<string, DependencyScope>>,
    fallbackDirectScopes: ReadonlyMap<string, DependencyScope>,
    warnings: string[],
  ): ParsedLockfileEntry[] {
    const lockDir = file.directoryRel;
    const lockfilePath = file.relativePath;

    try {
      const parsed = JSON.parse(content) as {
        packages?: Record<
          string,
          {
            version?: string;
            dev?: boolean;
            link?: boolean;
            resolved?: string;
            dependencies?: Record<string, string>;
            devDependencies?: Record<string, string>;
            optionalDependencies?: Record<string, string>;
          }
        >;
        dependencies?: Record<string, LockV1Entry>;
      };

      const entries: ParsedLockfileEntry[] = [];
      const seen = new Set<string>();

      if (parsed.packages && typeof parsed.packages === 'object') {
        // Identify workspace entries in packages (keys without node_modules/ plus '')
        const workspaceDirectMaps = new Map<string, Map<string, DependencyScope>>();
        const workspacePrefixes: string[] = [];

        for (const [pkgKey, meta] of Object.entries(parsed.packages)) {
          if (pkgKey.includes('node_modules/') || meta?.link) continue;
          const wsDir = pkgKey === '' ? lockDir : joinRelPaths(lockDir, pkgKey);
          if (pkgKey !== '') {
            workspacePrefixes.push(pkgKey);
          }
          const directMap = new Map<string, DependencyScope>();
          const manifestScopes = directScopesByWorkspaceDir.get(wsDir);
          for (const name of Object.keys(meta?.dependencies ?? {})) {
            directMap.set(name.toLowerCase(), manifestScopes?.get(name.toLowerCase()) ?? 'production');
          }
          for (const name of Object.keys(meta?.optionalDependencies ?? {})) {
            if (!directMap.has(name.toLowerCase())) {
              directMap.set(name.toLowerCase(), manifestScopes?.get(name.toLowerCase()) ?? 'production');
            }
          }
          for (const name of Object.keys(meta?.devDependencies ?? {})) {
            if (!directMap.has(name.toLowerCase())) {
              directMap.set(name.toLowerCase(), manifestScopes?.get(name.toLowerCase()) ?? 'development');
            }
          }
          if (manifestScopes) {
            for (const [nameLower, sc] of manifestScopes.entries()) {
              if (!directMap.has(nameLower)) {
                directMap.set(nameLower, sc);
              }
            }
          }
          workspaceDirectMaps.set(wsDir, directMap);
        }

        // Longest prefix first when matching nested workspace node_modules
        workspacePrefixes.sort((a, b) => b.length - a.length);

        const parentMap = new Map<string, Set<string>>();
        for (const [pkgKey, meta] of Object.entries(parsed.packages)) {
          if (!pkgKey) continue;
          const nmMarker = 'node_modules/';
          const lastIdx = pkgKey.lastIndexOf(nmMarker);
          if (lastIdx < 0) continue;
          const parentName = pkgKey.slice(lastIdx + nmMarker.length);
          if (!parentName) continue;
          for (const childName of Object.keys(meta?.dependencies ?? {})) {
            const set = parentMap.get(childName.toLowerCase()) ?? new Set<string>();
            set.add(parentName);
            parentMap.set(childName.toLowerCase(), set);
          }
        }

        for (const [pkgKey, meta] of Object.entries(parsed.packages)) {
          if (!pkgKey || meta?.link || typeof meta?.version !== 'string') continue;
          const nmMarker = 'node_modules/';
          const firstIdx = pkgKey.indexOf(nmMarker);
          const lastIdx = pkgKey.lastIndexOf(nmMarker);
          if (lastIdx < 0) continue;
          const name = pkgKey.slice(lastIdx + nmMarker.length);
          if (!name) continue;

          // Determine which workspace owns this node_modules entry
          const beforeFirstNm = firstIdx > 0 ? pkgKey.slice(0, firstIdx).replace(/\/$/, '') : '';
          let workspaceDir = lockDir;
          if (beforeFirstNm) {
            const matchedPrefix =
              workspacePrefixes.find(
                (p) => beforeFirstNm === p || beforeFirstNm.startsWith(`${p}/`),
              ) ?? beforeFirstNm;
            workspaceDir = joinRelPaths(lockDir, matchedPrefix);
          }

          const isTopLevelInWorkspace =
            beforeFirstNm
              ? pkgKey === `${beforeFirstNm}/node_modules/${name}`
              : pkgKey === `node_modules/${name}`;

          const wsDirectMap =
            workspaceDirectMaps.get(workspaceDir) ??
            directScopesByWorkspaceDir.get(workspaceDir) ??
            fallbackDirectScopes;
          const directScope = wsDirectMap.get(name.toLowerCase());
          const classification: DependencyClassification =
            isTopLevelInWorkspace && directScope ? 'direct' : 'transitive';

          const dedupeKey = `${workspaceDir}:${name.toLowerCase()}@${meta.version}`;
          if (seen.has(dedupeKey)) continue;
          seen.add(dedupeKey);

          const parents =
            classification === 'transitive'
              ? [...(parentMap.get(name.toLowerCase()) ?? [])].slice(0, 8)
              : undefined;

          entries.push({
            ecosystem: 'nodejs',
            packageManager: 'npm',
            name,
            resolvedVersion: meta.version,
            classification,
            scope: directScope ?? (meta.dev ? 'development' : 'production'),
            lockfilePath,
            lockfileDir: lockDir,
            workspaceDir,
            ...(parents && parents.length > 0 ? {parentPackages: parents} : {}),
          });
        }

        if (entries.length > 0) {
          return entries;
        }
      }

      // Fallback for lockfileVersion 1
      if (parsed.dependencies && typeof parsed.dependencies === 'object') {
        const walkV1 = (
          tree: Record<string, LockV1Entry>,
          isRoot: boolean,
          parentName?: string,
        ) => {
          for (const [name, meta] of Object.entries(tree)) {
            if (!meta || typeof meta.version !== 'string') continue;
            const directScope = fallbackDirectScopes.get(name.toLowerCase());
            const classification: DependencyClassification =
              isRoot && directScope ? 'direct' : 'transitive';
            const dedupeKey = `${lockDir}:${name.toLowerCase()}@${meta.version}`;
            if (!seen.has(dedupeKey)) {
              seen.add(dedupeKey);
              entries.push({
                ecosystem: 'nodejs',
                packageManager: 'npm',
                name,
                resolvedVersion: meta.version,
                classification,
                scope: directScope ?? (meta.dev ? 'development' : 'production'),
                lockfilePath,
                lockfileDir: lockDir,
                workspaceDir: lockDir,
                ...(parentName ? {parentPackages: [parentName]} : {}),
              });
            }
            if (meta.dependencies && typeof meta.dependencies === 'object') {
              walkV1(meta.dependencies, false, name);
            }
          }
        };
        walkV1(parsed.dependencies, true);
      }

      return entries;
    } catch {
      warnings.push(`Invalid JSON in lockfile ${lockfilePath}.`);
      return [];
    }
  }

  private parsePnpmLockYaml(
    file: DiscoveredFile,
    content: string,
    directScopesByWorkspaceDir: ReadonlyMap<string, ReadonlyMap<string, DependencyScope>>,
    fallbackDirectScopes: ReadonlyMap<string, DependencyScope>,
    warnings: string[],
  ): ParsedLockfileEntry[] {
    const lockDir = file.directoryRel;
    const lockfilePath = file.relativePath;

    const entries: ParsedLockfileEntry[] = [];
    const seen = new Set<string>();
    // Keyed by workspaceDir -> lowerName -> {name, version, scope}
    const directByWorkspace = new Map<
      string,
      Map<string, {name: string; version: string; scope: DependencyScope}>
    >();
    const directVersionPairs = new Set<string>();

    const lines = content.split(/\r?\n/);
    let section: 'none' | 'importers' | 'dependencies' | 'devDependencies' | 'optionalDependencies' | 'packages' = 'none';
    let currentImporterWorkspace = lockDir;
    let currentDirectName: string | null = null;
    let currentDirectScope: DependencyScope = 'production';

    const pnpmParentMap = new Map<string, Set<string>>();
    let currentPnpmPkgName: string | null = null;
    let inPnpmPkgDeps = false;

    const recordDirect = (
      workspaceDir: string,
      pkgName: string,
      version: string,
      scope: DependencyScope,
    ) => {
      if (!/^\d+\.\d+\.\d+/.test(version)) return;
      const wsMap =
        directByWorkspace.get(workspaceDir) ??
        new Map<string, {name: string; version: string; scope: DependencyScope}>();
      const manifestScope = directScopesByWorkspaceDir
        .get(workspaceDir)
        ?.get(pkgName.toLowerCase());
      wsMap.set(pkgName.toLowerCase(), {
        name: pkgName,
        version,
        scope: manifestScope ?? scope,
      });
      directByWorkspace.set(workspaceDir, wsMap);
      directVersionPairs.add(`${pkgName.toLowerCase()}@${version}`);
    };

    for (const rawLine of lines) {
      if (!rawLine.trim() || rawLine.trim().startsWith('#')) continue;
      const indent = rawLine.length - rawLine.trimStart().length;
      const trimmed = rawLine.trim();

      if (indent === 0) {
        currentDirectName = null;
        currentPnpmPkgName = null;
        inPnpmPkgDeps = false;
        currentImporterWorkspace = lockDir;
        if (trimmed === 'importers:') {
          section = 'importers';
        } else if (trimmed === 'dependencies:') {
          section = 'dependencies';
          currentDirectScope = 'production';
        } else if (trimmed === 'devDependencies:') {
          section = 'devDependencies';
          currentDirectScope = 'development';
        } else if (trimmed === 'optionalDependencies:') {
          section = 'optionalDependencies';
          currentDirectScope = 'production';
        } else if (trimmed === 'packages:') {
          section = 'packages';
        } else {
          section = 'none';
        }
        continue;
      }

      if (section === 'importers') {
        if (indent === 2 && trimmed.endsWith(':')) {
          const rawKey = trimmed.slice(0, -1).trim().replace(/^['"]|['"]$/g, '');
          const clean = rawKey.replace(/^\.\//, '').replace(/\/+$/, '');
          currentImporterWorkspace =
            clean === '.' || clean === '' ? lockDir : joinRelPaths(lockDir, clean);
          currentDirectName = null;
          continue;
        }
        if (indent === 4) {
          if (trimmed === 'dependencies:' || trimmed === 'optionalDependencies:') {
            currentDirectScope = 'production';
          } else if (trimmed === 'devDependencies:') {
            currentDirectScope = 'development';
          }
          currentDirectName = null;
          continue;
        }
      }

      if (
        section === 'dependencies' ||
        section === 'devDependencies' ||
        section === 'optionalDependencies' ||
        section === 'importers'
      ) {
        const effectiveScope: DependencyScope =
          section === 'devDependencies'
            ? 'development'
            : section === 'dependencies' || section === 'optionalDependencies'
              ? 'production'
              : currentDirectScope;

        const inlineMatch = /^['"]?([^'":]+)['"]?:\s*([0-9]+\.[0-9]+\.[0-9]+[^\s(]*)$/.exec(
          trimmed,
        );
        if (inlineMatch && (indent === 2 || indent === 6)) {
          const pkgName = inlineMatch[1];
          const ver = inlineMatch[2].split('(')[0].trim();
          recordDirect(currentImporterWorkspace, pkgName, ver, effectiveScope);
          currentDirectName = null;
          continue;
        }

        const keyMatch = /^['"]?([^'":]+)['"]?:\s*$/.exec(trimmed);
        if (keyMatch && (indent === 2 || indent === 6)) {
          currentDirectName = keyMatch[1];
          continue;
        }

        const verMatch = /^version:\s*['"]?([^\s'"]+)['"]?/.exec(trimmed);
        if (verMatch && currentDirectName) {
          const rawVer = verMatch[1].trim();
          if (!rawVer.startsWith('link:') && !rawVer.startsWith('file:')) {
            const cleanVer = rawVer.split('(')[0].trim();
            recordDirect(currentImporterWorkspace, currentDirectName, cleanVer, effectiveScope);
          }
          continue;
        }
      }

      if (section === 'packages') {
        if (
          indent === 2 &&
          (trimmed.endsWith(':') || /:\s*\{\}\s*$/.test(trimmed))
        ) {
          const rawKey = trimmed.replace(/:\s*(?:\{\})?\s*$/, '');
          const parsedKey = parsePnpmPackageKey(rawKey);
          currentPnpmPkgName = parsedKey?.name ?? null;
          inPnpmPkgDeps = false;
          if (!parsedKey) continue;

          // If this exact name@version is already represented as a direct importer entry, don't double-emit as transitive
          const pkgVerToken = `${parsedKey.name.toLowerCase()}@${parsedKey.version}`;
          if (directVersionPairs.has(pkgVerToken)) {
            continue;
          }

          const dedupeKey = `${lockDir}:${pkgVerToken}`;
          if (seen.has(dedupeKey)) continue;
          seen.add(dedupeKey);

          const fallbackScope = fallbackDirectScopes.get(parsedKey.name.toLowerCase());
          entries.push({
            ecosystem: 'nodejs',
            packageManager: 'pnpm',
            name: parsedKey.name,
            resolvedVersion: parsedKey.version,
            classification: fallbackScope ? 'direct' : 'transitive',
            scope: fallbackScope ?? 'production',
            lockfilePath,
            lockfileDir: lockDir,
            workspaceDir: lockDir,
          });
        } else if (indent === 4 && currentPnpmPkgName) {
          inPnpmPkgDeps =
            trimmed === 'dependencies:' || trimmed === 'optionalDependencies:';
        } else if (indent === 6 && currentPnpmPkgName && inPnpmPkgDeps) {
          const childMatch = /^['"]?([^'":]+)['"]?:/.exec(trimmed);
          if (childMatch) {
            const childLower = childMatch[1].toLowerCase();
            const parents = pnpmParentMap.get(childLower) ?? new Set<string>();
            parents.add(currentPnpmPkgName);
            pnpmParentMap.set(childLower, parents);
          }
        }
      }
    }

    // Emit direct entries per workspace importer (preserving each importer's distinct version)
    const directEntries: ParsedLockfileEntry[] = [];
    for (const [workspaceDir, wsMap] of directByWorkspace.entries()) {
      for (const [, info] of wsMap.entries()) {
        directEntries.push({
          ecosystem: 'nodejs',
          packageManager: 'pnpm',
          name: info.name,
          resolvedVersion: info.version,
          classification: 'direct',
          scope: info.scope,
          lockfilePath,
          lockfileDir: lockDir,
          workspaceDir,
        });
      }
    }

    // Attach collected transitive parent chains in pnpm-lock.yaml
    for (let i = 0; i < entries.length; i += 1) {
      const entry = entries[i]!;
      if (entry.classification === 'transitive') {
        const parents = [...(pnpmParentMap.get(entry.name.toLowerCase()) ?? [])].slice(0, 8);
        if (parents.length > 0) {
          entries[i] = {...entry, parentPackages: parents};
        }
      }
    }

    const combined = [...directEntries, ...entries];

    if (combined.length === 0 && !content.includes('lockfileVersion')) {
      warnings.push(`Could not recognize pnpm-lock.yaml format in ${lockfilePath}.`);
    }

    return combined;
  }

  private parseYarnLock(
    file: DiscoveredFile,
    content: string,
    scopedDirectScopes: ReadonlyMap<string, DependencyScope>,
    warnings: string[],
  ): ParsedLockfileEntry[] {
    const lockDir = file.directoryRel;
    const lockfilePath = file.relativePath;

    const entries: ParsedLockfileEntry[] = [];
    const seenByNameVer = new Map<string, {idx: number; reqs: Set<string>}>();
    const lines = content.split(/\r?\n/);

    let currentSpecs: Array<{name: string; requested: string}> = [];

    for (const rawLine of lines) {
      if (!rawLine.trim() || rawLine.trim().startsWith('#')) continue;
      const indent = rawLine.length - rawLine.trimStart().length;
      const trimmed = rawLine.trim();

      if (indent === 0 && trimmed.endsWith(':')) {
        if (trimmed === '__metadata:') {
          currentSpecs = [];
          continue;
        }
        const header = trimmed.slice(0, -1);
        const specs = header.split(',').map((s) => s.trim().replace(/^["']|["']$/g, ''));
        const parsedSpecs: Array<{name: string; requested: string}> = [];

        for (const spec of specs) {
          // Handle Yarn Berry descriptors like @scope/pkg@npm:^1.0.0 or pkg@npm:^1.0.0
          // and Yarn v1 descriptors like @scope/pkg@^1.0.0 or pkg@^1.0.0
          const protoMatch = /^(@?[^@]+)@(?:npm|workspace|patch|portal|file|link):(.+)$/.exec(
            spec,
          );
          if (protoMatch) {
            parsedSpecs.push({
              name: protoMatch[1]!.trim(),
              requested: protoMatch[2]!.trim(),
            });
            continue;
          }
          const idx = spec.lastIndexOf('@');
          if (idx > 0) {
            const cleanName = spec.slice(0, idx).trim();
            const requested = spec.slice(idx + 1).trim();
            if (cleanName) {
              parsedSpecs.push({name: cleanName, requested});
            }
          }
        }
        currentSpecs = parsedSpecs;
        continue;
      }

      if (indent >= 2 && currentSpecs.length > 0) {
        const verMatch = /^version(?::|\s)\s*["']?([^"'\s]+)["']?/.exec(trimmed);
        if (verMatch) {
          const resolvedVersion = verMatch[1];
          for (const spec of currentSpecs) {
            const dedupeKey = `${spec.name.toLowerCase()}@${resolvedVersion}`;
            const existing = seenByNameVer.get(dedupeKey);
            if (existing) {
              existing.reqs.add(spec.requested);
              entries[existing.idx] = {
                ...entries[existing.idx]!,
                requestedVersions: [...existing.reqs],
              };
              continue;
            }

            const reqSet = new Set<string>([spec.requested]);
            const directScope = scopedDirectScopes.get(spec.name.toLowerCase());
            const entryIdx = entries.length;
            seenByNameVer.set(dedupeKey, {idx: entryIdx, reqs: reqSet});
            entries.push({
              ecosystem: 'nodejs',
              packageManager: 'yarn',
              name: spec.name,
              resolvedVersion,
              classification: directScope ? 'direct' : 'transitive',
              scope: directScope ?? 'production',
              lockfilePath,
              lockfileDir: lockDir,
              workspaceDir: lockDir,
              requestedVersion: spec.requested,
              requestedVersions: [spec.requested],
            });
          }
          currentSpecs = [];
        }
      }
    }

    if (entries.length === 0 && content.trim().length > 0) {
      warnings.push(`No dependency entries parsed from ${lockfilePath}.`);
    }

    return entries;
  }

  private parseNuGetPackagesLock(
    file: DiscoveredFile,
    content: string,
    warnings: string[],
  ): ParsedLockfileEntry[] {
    const lockDir = file.directoryRel;
    const lockfilePath = file.relativePath;

    try {
      const parsed = JSON.parse(content) as {
        version?: number;
        dependencies?: Record<
          string,
          Record<
            string,
            {
              type?: string;
              requested?: string;
              resolved?: string;
              dependencies?: Record<string, string>;
            }
          >
        >;
      };

      const entries: ParsedLockfileEntry[] = [];
      const seen = new Set<string>();
      const parentMap = new Map<string, Set<string>>();

      for (const pkgMap of Object.values(parsed.dependencies ?? {})) {
        if (!pkgMap || typeof pkgMap !== 'object') continue;
        for (const [parentName, info] of Object.entries(pkgMap)) {
          for (const childName of Object.keys(info?.dependencies ?? {})) {
            const set = parentMap.get(childName.toLowerCase()) ?? new Set<string>();
            set.add(parentName);
            parentMap.set(childName.toLowerCase(), set);
          }
        }
      }

      for (const pkgMap of Object.values(parsed.dependencies ?? {})) {
        if (!pkgMap || typeof pkgMap !== 'object') continue;
        for (const [name, info] of Object.entries(pkgMap)) {
          if (!info?.resolved) continue;
          const isDirect = info.type?.toLowerCase() === 'direct';
          const key = `${name.toLowerCase()}@${info.resolved}`;
          if (seen.has(key)) continue;
          seen.add(key);

          const parents = !isDirect
            ? [...(parentMap.get(name.toLowerCase()) ?? [])].slice(0, 8)
            : undefined;

          entries.push({
            ecosystem: 'dotnet',
            packageManager: 'nuget',
            name,
            resolvedVersion: info.resolved,
            classification: isDirect ? 'direct' : 'transitive',
            scope: 'production',
            lockfilePath,
            lockfileDir: lockDir,
            workspaceDir: lockDir,
            requestedVersion: info.requested ?? null,
            ...(parents && parents.length > 0 ? {parentPackages: parents} : {}),
          });
        }
      }

      return entries;
    } catch {
      warnings.push(`Invalid JSON in ${lockfilePath}.`);
      return [];
    }
  }
}

interface LockV1Entry {
  version?: string;
  dev?: boolean;
  dependencies?: Record<string, LockV1Entry>;
}

function manifestPriority(fileName: string): number {
  const lower = fileName.toLowerCase();
  if (lower === 'directory.packages.props') return 1;
  if (lower === 'directory.build.props') return 2;
  if (lower === 'global.json') return 3;
  return 4;
}

function joinRelPaths(base: string, sub: string): string {
  const cleanBase = base.replace(/^\/+|\/+$/g, '');
  const cleanSub = sub.replace(/^\.\//, '').replace(/^\/+|\/+$/g, '');
  if (!cleanBase) return cleanSub;
  if (!cleanSub) return cleanBase;
  return `${cleanBase}/${cleanSub}`;
}

function dirnameRel(relPath: string): string {
  const idx = relPath.lastIndexOf('/');
  return idx > 0 ? relPath.slice(0, idx) : '';
}

function listAncestorDirs(dirRel: string): string[] {
  const result: string[] = [];
  let cur = dirRel;
  while (true) {
    result.push(cur);
    if (!cur) break;
    const idx = cur.lastIndexOf('/');
    cur = idx > 0 ? cur.slice(0, idx) : '';
  }
  return result;
}

function toRelativeSubdir(ancestorDir: string, candidateDir: string): string | null {
  if (!ancestorDir) return candidateDir;
  if (candidateDir.startsWith(`${ancestorDir}/`)) {
    return candidateDir.slice(ancestorDir.length + 1);
  }
  return null;
}

function parsePnpmWorkspaceYaml(content: string): string[] {
  const globs: string[] = [];
  const lines = content.split(/\r?\n/);
  let inPackages = false;

  for (const raw of lines) {
    const trimmed = raw.trim();
    if (!trimmed || trimmed.startsWith('#')) continue;
    const indent = raw.length - raw.trimStart().length;
    if (indent === 0) {
      inPackages = trimmed === 'packages:';
      continue;
    }
    if (inPackages && trimmed.startsWith('-')) {
      const val = trimmed
        .slice(1)
        .trim()
        .replace(/^['"]|['"]$/g, '');
      if (val) globs.push(val);
    }
  }
  return globs;
}

function matchesWorkspaceGlobs(
  relDir: string,
  globs: readonly string[],
): boolean {
  const normalized = relDir.replace(/^\.\//, '').replace(/\/+$/, '');
  let matched = false;
  for (const rawGlob of globs) {
    const isNegated = rawGlob.startsWith('!');
    const pattern = (isNegated ? rawGlob.slice(1) : rawGlob)
      .trim()
      .replace(/^\.\//, '')
      .replace(/\/+$/, '');
    if (!pattern) continue;
    if (globToRegExp(pattern).test(normalized)) {
      matched = !isNegated;
    }
  }
  return matched;
}

function globToRegExp(glob: string): RegExp {
  let out = '^';
  let i = 0;
  while (i < glob.length) {
    const ch = glob[i]!;
    if (ch === '*' && glob[i + 1] === '*') {
      if (glob[i + 2] === '/') {
        out += '(?:.*/)?';
        i += 3;
      } else {
        out += '.*';
        i += 2;
      }
    } else if (ch === '*') {
      out += '[^/]*';
      i += 1;
    } else if (ch === '?') {
      out += '[^/]';
      i += 1;
    } else {
      out += ch.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
      i += 1;
    }
  }
  out += '$';
  return new RegExp(out);
}

function extractPackageLockWorkspaceMembers(
  lockDir: string,
  content: string,
): Set<string> {
  const members = new Set<string>();
  try {
    const parsed = JSON.parse(content) as {
      packages?: Record<string, {link?: boolean; resolved?: string}>;
    };
    for (const [key, meta] of Object.entries(parsed.packages ?? {})) {
      if (!key) continue;
      if (!key.includes('node_modules/') && !meta?.link) {
        members.add(joinRelPaths(lockDir, key));
      } else if (meta?.link && typeof meta.resolved === 'string') {
        members.add(joinRelPaths(lockDir, meta.resolved));
      }
    }
  } catch {
    // Ignore parse error; full pass will report invalid JSON warning
  }
  return members;
}

function extractPnpmLockImporters(
  lockDir: string,
  content: string,
): Set<string> {
  const members = new Set<string>();
  const lines = content.split(/\r?\n/);
  let inImporters = false;

  for (const raw of lines) {
    if (!raw.trim() || raw.trim().startsWith('#')) continue;
    const indent = raw.length - raw.trimStart().length;
    const trimmed = raw.trim();
    if (indent === 0) {
      inImporters = trimmed === 'importers:';
      continue;
    }
    if (inImporters && indent === 2 && trimmed.endsWith(':')) {
      const clean = trimmed
        .slice(0, -1)
        .trim()
        .replace(/^['"]|['"]$/g, '')
        .replace(/^\.\//, '')
        .replace(/\/+$/, '');
      if (clean && clean !== '.') {
        members.add(joinRelPaths(lockDir, clean));
      }
    }
  }
  return members;
}

function parsePnpmPackageKey(rawKey: string): {name: string; version: string} | null {
  const cleaned = rawKey.trim().replace(/^['"]|['"]$/g, '').replace(/^\//, '');
  const withoutPeer = cleaned.split('(')[0] ?? cleaned;
  // v9 format: name@1.2.3 or @scope/name@1.2.3 ; v6/v5 format: name@1.2.3 or name/1.2.3
  const atIdx = withoutPeer.lastIndexOf('@');
  if (atIdx > 0) {
    const name = withoutPeer.slice(0, atIdx);
    const version = withoutPeer.slice(atIdx + 1);
    if (/^\d+\.\d+\.\d+/.test(version)) {
      return {name, version};
    }
  }
  const slashIdx = withoutPeer.lastIndexOf('/');
  if (slashIdx > 0) {
    const name = withoutPeer.slice(0, slashIdx);
    const version = withoutPeer.slice(slashIdx + 1);
    if (/^\d+\.\d+\.\d+/.test(version)) {
      return {name, version};
    }
  }
  return null;
}

function stripXmlComments(xml: string): string {
  return xml.replace(/<!--[\s\S]*?-->/g, '');
}

function substituteMsBuildProperties(
  value: string,
  properties: ReadonlyMap<string, string>,
): string {
  let current = value;
  for (let pass = 0; pass < 5; pass += 1) {
    let changed = false;
    const next = current.replace(/\$\(([A-Za-z_][A-Za-z0-9_.-]*)\)/g, (full, propName: string) => {
      // Case-insensitive lookup per MSBuild property semantics
      for (const [k, v] of properties.entries()) {
        if (k.toLowerCase() === propName.toLowerCase()) {
          changed = true;
          return v;
        }
      }
      return full;
    });
    current = next;
    if (!changed) break;
  }
  return current;
}

function containsUnresolvedMsBuildExpr(value: string): boolean {
  return /\$\([^)]+\)/.test(value);
}

function resolveRelativeRepoPath(
  baseDirRel: string,
  rawTarget: string,
): string | null {
  const normalized = rawTarget.replaceAll('\\', '/').trim();
  if (!normalized || normalized.startsWith('/') || /^[A-Za-z]:/.test(normalized)) {
    return null;
  }
  const baseParts = baseDirRel ? baseDirRel.split('/').filter(Boolean) : [];
  for (const part of normalized.split('/')) {
    if (!part || part === '.') continue;
    if (part === '..') {
      if (baseParts.length === 0) {
        return null;
      }
      baseParts.pop();
    } else {
      baseParts.push(part);
    }
  }
  return baseParts.join('/');
}

function extractXmlPackageElements(
  xml: string,
  tagName: string,
): Array<{
  include: string | null;
  version: string | null;
  versionOverride: string | null;
  privateAssetsAll: boolean;
  conditional: boolean;
}> {
  const results: Array<{
    include: string | null;
    version: string | null;
    versionOverride: string | null;
    privateAssetsAll: boolean;
    conditional: boolean;
  }> = [];

  // Precompute conditional spans from <ItemGroup Condition="..."> and <When ...> / <Otherwise>
  const conditionalSpans: Array<[number, number]> = [];
  const itemGroupRegex = /<ItemGroup\b([^>]*)>([\s\S]*?)<\/ItemGroup>/gi;
  let igMatch: RegExpExecArray | null;
  while ((igMatch = itemGroupRegex.exec(xml)) !== null) {
    if (/\bCondition\s*=/i.test(igMatch[1] ?? '')) {
      conditionalSpans.push([igMatch.index, igMatch.index + igMatch[0].length]);
    }
  }
  const whenRegex = /<(?:When|Otherwise)\b[^>]*>[\s\S]*?<\/(?:When|Otherwise)>/gi;
  let wMatch: RegExpExecArray | null;
  while ((wMatch = whenRegex.exec(xml)) !== null) {
    conditionalSpans.push([wMatch.index, wMatch.index + wMatch[0].length]);
  }

  const elementRegex = new RegExp(
    `<${tagName}\\b([^>]*?)(?:/>|>([\\s\\S]*?)</${tagName}>)`,
    'gi',
  );

  let match: RegExpExecArray | null;
  while ((match = elementRegex.exec(xml)) !== null) {
    const attrs = match[1] ?? '';
    const inner = match[2] ?? '';
    const offset = match.index;

    const inConditionalContainer = conditionalSpans.some(
      ([start, end]) => offset >= start && offset <= end,
    );
    const hasConditionAttr =
      /\bCondition\s*=/i.test(attrs) || /\bCondition\s*=/i.test(inner);

    const include =
      readXmlAttr(attrs, 'Include') ?? readXmlAttr(attrs, 'Update');
    const attrVersion = readXmlAttr(attrs, 'Version');
    const attrVersionOverride = readXmlAttr(attrs, 'VersionOverride');
    const attrPrivateAssets = readXmlAttr(attrs, 'PrivateAssets');

    const innerVersionMatch = /<Version(?:\s[^>]*)?>\s*([^<]+?)\s*<\/Version>/i.exec(inner);
    const innerOverrideMatch = /<VersionOverride(?:\s[^>]*)?>\s*([^<]+?)\s*<\/VersionOverride>/i.exec(
      inner,
    );
    const innerPrivateMatch = /<PrivateAssets(?:\s[^>]*)?>\s*([^<]+?)\s*<\/PrivateAssets>/i.exec(
      inner,
    );

    const privateAssetsVal = (attrPrivateAssets ?? innerPrivateMatch?.[1] ?? '').toLowerCase();

    results.push({
      include: include?.trim() ?? null,
      version: (attrVersion ?? innerVersionMatch?.[1])?.trim() ?? null,
      versionOverride: (attrVersionOverride ?? innerOverrideMatch?.[1])?.trim() ?? null,
      privateAssetsAll: privateAssetsVal.includes('all'),
      conditional: inConditionalContainer || hasConditionAttr,
    });
  }

  return results;
}

function readXmlAttr(attrs: string, name: string): string | null {
  const regex = new RegExp(`\\b${name}\\s*=\\s*["']([^"']+)["']`, 'i');
  return regex.exec(attrs)?.[1] ?? null;
}

function parseSolutionProjectPaths(slnDirRel: string, content: string): string[] {
  const results: string[] = [];
  const seen = new Set<string>();
  const regex = /Project\([^)]*\)\s*=\s*"[^"]*"\s*,\s*"([^"]+\.(?:csproj|fsproj))"\s*,/gi;
  let match: RegExpExecArray | null;
  while ((match = regex.exec(content)) !== null) {
    const rawRel = match[1]?.trim();
    if (!rawRel) continue;
    const resolved = resolveRelativeRepoPath(slnDirRel, rawRel);
    if (resolved && !seen.has(resolved.toLowerCase())) {
      seen.add(resolved.toLowerCase());
      results.push(resolved);
    }
  }
  return results;
}
