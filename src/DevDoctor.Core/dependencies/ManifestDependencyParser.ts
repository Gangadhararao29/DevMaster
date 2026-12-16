import type {IFileSystem} from '../abstractions/EnvironmentAbstractions.ts';
import {joinPath, normalizePathSeparators} from '../detection/PathResolver.ts';
import type {
  DependencyClassification,
  DependencyScope,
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
    const centralPackageVersions = new Map<string, {version: string; source: string}>();
    let centralManagementEnabled = false;

    const manifestDependencies: ParsedManifestDependency[] = [];
    const lockfileEntries: ParsedLockfileEntry[] = [];

    const nodeManifestDirs = new Set<string>();
    const nodeLockfileDirs = new Set<string>();
    const dotnetProjectFiles: Array<{
      relativePath: string;
      dirRel: string;
      hasPackages: boolean;
    }> = [];
    const dotnetLockfileDirs = new Set<string>();

    // Pass 1: Read manifests (Directory.Build.props & Directory.Packages.props first for CPM context)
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
        const result = this.parsePackageJson(file.relativePath, content, warnings);
        if (result.packageManager) {
          packageManagersSet.add(result.packageManager);
        }
        if (result.nodeEngine && !nodeEngineConstraint) {
          nodeEngineConstraint = result.nodeEngine;
        }
        if (result.deps.length > 0) {
          nodeManifestDirs.add(file.directoryRel);
          manifestDependencies.push(...result.deps);
        }
      } else if (lower === 'directory.packages.props') {
        packageManagersSet.add('nuget');
        const cpm = this.parseDirectoryPackagesProps(file.relativePath, content, warnings);
        if (cpm.enabled !== false) {
          centralManagementEnabled = true;
        }
        for (const [pkg, ver] of cpm.versions.entries()) {
          centralPackageVersions.set(pkg.toLowerCase(), {
            version: ver,
            source: file.relativePath,
          });
        }
        for (const globalRef of cpm.globalRefs) {
          manifestDependencies.push(globalRef);
        }
      } else if (lower === 'directory.build.props') {
        packageManagersSet.add('nuget');
        const buildProps = this.parseDotNetXmlFile(
          file.relativePath,
          content,
          centralPackageVersions,
          warnings,
        );
        if (buildProps.centralManagement === true) {
          centralManagementEnabled = true;
        }
        for (const tfm of buildProps.tfms) dotnetTfmSet.add(tfm);
        manifestDependencies.push(...buildProps.deps);
      } else if (lower.endsWith('.csproj') || lower.endsWith('.fsproj')) {
        packageManagersSet.add('nuget');
        const proj = this.parseDotNetXmlFile(
          file.relativePath,
          content,
          centralPackageVersions,
          warnings,
        );
        if (proj.centralManagement === true) {
          centralManagementEnabled = true;
        }
        for (const tfm of proj.tfms) dotnetTfmSet.add(tfm);
        manifestDependencies.push(...proj.deps);
        dotnetProjectFiles.push({
          relativePath: file.relativePath,
          dirRel: file.directoryRel,
          hasPackages: proj.deps.length > 0,
        });
      } else if (lower === '.nvmrc' || lower === '.node-version') {
        const line = content
          .split(/\r?\n/)
          .map((l) => l.trim())
          .find((l) => l.length > 0 && !l.startsWith('#'));
        if (line && !nodeEngineConstraint) {
          nodeEngineConstraint = line;
        }
      }
    }

    // Apply central management resolution if Directory.Packages.props came after or alongside .csproj
    if (centralManagementEnabled || centralPackageVersions.size > 0) {
      for (let i = 0; i < manifestDependencies.length; i += 1) {
        const dep = manifestDependencies[i];
        if (dep.ecosystem === 'dotnet' && !dep.declaredVersion) {
          const cpmEntry = centralPackageVersions.get(dep.name.toLowerCase());
          if (cpmEntry) {
            manifestDependencies[i] = {
              ...dep,
              declaredVersion: cpmEntry.version,
              centrallyManaged: true,
              sourceManifest: `${dep.sourceManifest} (${cpmEntry.source})`,
            };
          }
        }
      }
    }

    // Build lookup of direct Node dependencies for lockfile direct/transitive classification
    const directNodeScopeMap = new Map<string, DependencyScope>();
    for (const dep of manifestDependencies) {
      if (dep.ecosystem === 'nodejs') {
        directNodeScopeMap.set(dep.name.toLowerCase(), dep.scope);
      }
    }

    // Pass 2: Parse lockfiles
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
        nodeLockfileDirs.add(file.directoryRel);
        lockfileEntries.push(
          ...this.parsePackageLockJson(
            file.relativePath,
            content,
            directNodeScopeMap,
            warnings,
          ),
        );
      } else if (lower === 'pnpm-lock.yaml') {
        packageManagersSet.add('pnpm');
        nodeLockfileDirs.add(file.directoryRel);
        lockfileEntries.push(
          ...this.parsePnpmLockYaml(
            file.relativePath,
            content,
            directNodeScopeMap,
            warnings,
          ),
        );
      } else if (lower === 'yarn.lock') {
        packageManagersSet.add('yarn');
        nodeLockfileDirs.add(file.directoryRel);
        lockfileEntries.push(
          ...this.parseYarnLock(
            file.relativePath,
            content,
            directNodeScopeMap,
            warnings,
          ),
        );
      } else if (lower === 'packages.lock.json') {
        packageManagersSet.add('nuget');
        dotnetLockfileDirs.add(file.directoryRel);
        lockfileEntries.push(
          ...this.parseNuGetPackagesLock(file.relativePath, content, warnings),
        );
      }
    }

    // Infer npm as default if package.json had deps and no Node package manager was detected yet
    if (
      nodeManifestDirs.size > 0 &&
      !packageManagersSet.has('npm') &&
      !packageManagersSet.has('pnpm') &&
      !packageManagersSet.has('yarn')
    ) {
      packageManagersSet.add('npm');
    }

    // Check missing lockfiles (treat root lockfile as covering workspace sub-packages too)
    for (const dirRel of nodeManifestDirs) {
      if (!nodeLockfileDirs.has(dirRel) && !nodeLockfileDirs.has('')) {
        const label = dirRel ? `${dirRel}/package-lock.json` : 'package-lock.json';
        missingLockfiles.push(label);
      }
    }
    for (const proj of dotnetProjectFiles) {
      if (proj.hasPackages && !dotnetLockfileDirs.has(proj.dirRel)) {
        const lockRel = proj.dirRel
          ? `${proj.dirRel}/packages.lock.json`
          : 'packages.lock.json';
        missingLockfiles.push(lockRel);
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
      dotnetTargetFrameworks: [...dotnetTfmSet],
      manifestDependencies,
      lockfileEntries,
      warnings,
    };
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
    relativePath: string,
    content: string,
    warnings: string[],
  ): {
    packageManager: PackageManagerKind | null;
    nodeEngine: string | null;
    deps: ParsedManifestDependency[];
  } {
    try {
      const parsed = JSON.parse(content) as {
        packageManager?: string;
        engines?: {node?: string};
        dependencies?: Record<string, string>;
        devDependencies?: Record<string, string>;
        optionalDependencies?: Record<string, string>;
      };

      let pm: PackageManagerKind | null = null;
      if (typeof parsed.packageManager === 'string') {
        if (parsed.packageManager.startsWith('pnpm@')) pm = 'pnpm';
        else if (parsed.packageManager.startsWith('yarn@')) pm = 'yarn';
        else if (parsed.packageManager.startsWith('npm@')) pm = 'npm';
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
            packageManager: pm ?? 'npm',
            name,
            declaredVersion: version.trim(),
            scope,
            sourceManifest: relativePath,
          });
        }
      };

      pushDeps(parsed.dependencies, 'production');
      pushDeps(parsed.optionalDependencies, 'production');
      pushDeps(parsed.devDependencies, 'development');

      return {
        packageManager: pm,
        nodeEngine: parsed.engines?.node?.trim() ?? null,
        deps,
      };
    } catch {
      warnings.push(`Invalid JSON in ${relativePath}; Node.js dependencies skipped.`);
      return {packageManager: null, nodeEngine: null, deps: []};
    }
  }

  private parseDirectoryPackagesProps(
    relativePath: string,
    content: string,
    warnings: string[],
  ): {
    enabled: boolean | null;
    versions: Map<string, string>;
    globalRefs: ParsedManifestDependency[];
  } {
    const versions = new Map<string, string>();
    const globalRefs: ParsedManifestDependency[] = [];

    if (!/<Project[\s>]/i.test(content)) {
      warnings.push(`Malformed Directory.Packages.props at ${relativePath}.`);
      return {enabled: null, versions, globalRefs};
    }

    const enabledMatch = /<ManagePackageVersionsCentrally>\s*(true|false)\s*<\/ManagePackageVersionsCentrally>/i.exec(
      content,
    );
    const enabled = enabledMatch ? enabledMatch[1].toLowerCase() === 'true' : null;

    for (const tag of ['PackageVersion', 'GlobalPackageReference']) {
      const entries = extractXmlPackageElements(content, tag);
      for (const entry of entries) {
        if (!entry.include) continue;
        if (entry.version) {
          versions.set(entry.include, entry.version);
        }
        if (tag === 'GlobalPackageReference') {
          globalRefs.push({
            ecosystem: 'dotnet',
            packageManager: 'nuget',
            name: entry.include,
            declaredVersion: entry.version,
            scope: 'production',
            sourceManifest: relativePath,
            centrallyManaged: true,
          });
        }
      }
    }

    return {enabled, versions, globalRefs};
  }

  private parseDotNetXmlFile(
    relativePath: string,
    content: string,
    centralVersions: Map<string, {version: string; source: string}>,
    warnings: string[],
  ): {
    tfms: string[];
    centralManagement: boolean | null;
    deps: ParsedManifestDependency[];
  } {
    if (!/<Project[\s>]/i.test(content)) {
      warnings.push(`Malformed .NET XML manifest at ${relativePath}.`);
      return {tfms: [], centralManagement: null, deps: []};
    }

    const tfmMatch = /<TargetFrameworks?>\s*([^<]+?)\s*<\/TargetFrameworks?>/i.exec(content);
    const tfms = tfmMatch
      ? tfmMatch[1]
          .split(';')
          .map((t) => t.trim())
          .filter(Boolean)
      : [];

    const cpmMatch = /<ManagePackageVersionsCentrally>\s*(true|false)\s*<\/ManagePackageVersionsCentrally>/i.exec(
      content,
    );
    const centralManagement = cpmMatch ? cpmMatch[1].toLowerCase() === 'true' : null;

    const deps: ParsedManifestDependency[] = [];
    const pkgRefs = extractXmlPackageElements(content, 'PackageReference');
    for (const ref of pkgRefs) {
      if (!ref.include) continue;
      const cpm = centralVersions.get(ref.include.toLowerCase());
      const resolvedDeclared = ref.versionOverride ?? ref.version ?? cpm?.version ?? null;
      const isCpm = !ref.version && !ref.versionOverride && Boolean(cpm);

      deps.push({
        ecosystem: 'dotnet',
        packageManager: 'nuget',
        name: ref.include,
        declaredVersion: resolvedDeclared,
        scope: ref.privateAssetsAll ? 'development' : 'production',
        sourceManifest: isCpm ? `${relativePath} (${cpm!.source})` : relativePath,
        centrallyManaged: isCpm,
        targetFrameworks: tfms,
      });
    }

    return {tfms, centralManagement, deps};
  }

  private parsePackageLockJson(
    lockfilePath: string,
    content: string,
    directScopes: Map<string, DependencyScope>,
    warnings: string[],
  ): ParsedLockfileEntry[] {
    try {
      const parsed = JSON.parse(content) as {
        packages?: Record<
          string,
          {
            version?: string;
            dev?: boolean;
            dependencies?: Record<string, string>;
            devDependencies?: Record<string, string>;
          }
        >;
        dependencies?: Record<string, LockV1Entry>;
      };

      const entries: ParsedLockfileEntry[] = [];
      const seen = new Set<string>();

      if (parsed.packages && typeof parsed.packages === 'object') {
        const rootEntry = parsed.packages[''];
        const rootDirectNames = new Map<string, DependencyScope>();
        for (const name of Object.keys(rootEntry?.dependencies ?? {})) {
          rootDirectNames.set(name.toLowerCase(), 'production');
        }
        for (const name of Object.keys(rootEntry?.devDependencies ?? {})) {
          if (!rootDirectNames.has(name.toLowerCase())) {
            rootDirectNames.set(name.toLowerCase(), 'development');
          }
        }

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
          if (!pkgKey || typeof meta?.version !== 'string') continue;
          const nmMarker = 'node_modules/';
          const lastIdx = pkgKey.lastIndexOf(nmMarker);
          if (lastIdx < 0) continue;
          const name = pkgKey.slice(lastIdx + nmMarker.length);
          if (!name) continue;

          const isTopLevelNodeModules = pkgKey === `node_modules/${name}`;
          const directScope =
            rootDirectNames.get(name.toLowerCase()) ??
            directScopes.get(name.toLowerCase());
          const classification: DependencyClassification =
            isTopLevelNodeModules && directScope ? 'direct' : 'transitive';

          const dedupeKey = `${name.toLowerCase()}@${meta.version}`;
          if (seen.has(dedupeKey)) continue;
          seen.add(dedupeKey);

          const parents =
            classification === 'transitive'
              ? [...(parentMap.get(name.toLowerCase()) ?? [])].slice(0, 8)
              : undefined;

          entries.push({
            ecosystem: 'nodejs',
            name,
            resolvedVersion: meta.version,
            classification,
            scope: directScope ?? (meta.dev ? 'development' : 'production'),
            lockfilePath,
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
            const directScope = directScopes.get(name.toLowerCase());
            const classification: DependencyClassification =
              isRoot && directScope ? 'direct' : 'transitive';
            const dedupeKey = `${name.toLowerCase()}@${meta.version}`;
            if (!seen.has(dedupeKey)) {
              seen.add(dedupeKey);
              entries.push({
                ecosystem: 'nodejs',
                name,
                resolvedVersion: meta.version,
                classification,
                scope: directScope ?? (meta.dev ? 'development' : 'production'),
                lockfilePath,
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
    lockfilePath: string,
    content: string,
    directScopes: Map<string, DependencyScope>,
    warnings: string[],
  ): ParsedLockfileEntry[] {
    const entries: ParsedLockfileEntry[] = [];
    const seen = new Set<string>();
    const directPackages = new Map<string, {version: string; scope: DependencyScope}>();

    const lines = content.split(/\r?\n/);
    let section: 'none' | 'importers' | 'dependencies' | 'devDependencies' | 'packages' = 'none';
    let currentDirectName: string | null = null;
    let currentDirectScope: DependencyScope = 'production';

    const pnpmParentMap = new Map<string, Set<string>>();
    let currentPnpmPkgName: string | null = null;
    let inPnpmPkgDeps = false;

    for (const rawLine of lines) {
      if (!rawLine.trim() || rawLine.trim().startsWith('#')) continue;
      const indent = rawLine.length - rawLine.trimStart().length;
      const trimmed = rawLine.trim();

      if (indent === 0) {
        currentDirectName = null;
        currentPnpmPkgName = null;
        inPnpmPkgDeps = false;
        if (trimmed === 'importers:') {
          section = 'importers';
        } else if (trimmed === 'dependencies:') {
          section = 'dependencies';
          currentDirectScope = 'production';
        } else if (trimmed === 'devDependencies:') {
          section = 'devDependencies';
          currentDirectScope = 'development';
        } else if (trimmed === 'packages:') {
          section = 'packages';
        } else {
          section = 'none';
        }
        continue;
      }

      if (section === 'importers' && indent === 4) {
        if (trimmed === 'dependencies:') {
          currentDirectScope = 'production';
        } else if (trimmed === 'devDependencies:') {
          currentDirectScope = 'development';
        }
        currentDirectName = null;
        continue;
      }

      // Direct dependency block under dependencies: or importers['.']:
      if (
        section === 'dependencies' ||
        section === 'devDependencies' ||
        section === 'importers'
      ) {
        const inlineMatch = /^['"]?([^'":]+)['"]?:\s*([0-9]+\.[0-9]+\.[0-9]+[^\s(]*)$/.exec(
          trimmed,
        );
        if (inlineMatch && (indent === 2 || indent === 6)) {
          const pkgName = inlineMatch[1];
          const ver = inlineMatch[2].split('(')[0].trim();
          directPackages.set(pkgName.toLowerCase(), {
            version: ver,
            scope:
              section === 'devDependencies'
                ? 'development'
                : currentDirectScope,
          });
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
          const cleanVer = verMatch[1].split('(')[0].trim();
          if (/^\d+\.\d+\.\d+/.test(cleanVer)) {
            directPackages.set(currentDirectName.toLowerCase(), {
              version: cleanVer,
              scope:
                section === 'devDependencies'
                  ? 'development'
                  : currentDirectScope,
            });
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
          const dedupeKey = `${parsedKey.name.toLowerCase()}@${parsedKey.version}`;
          if (seen.has(dedupeKey)) continue;
          seen.add(dedupeKey);

          const directMatch = directPackages.get(parsedKey.name.toLowerCase());
          const manifestScope = directScopes.get(parsedKey.name.toLowerCase());
          const isDirect = Boolean(
            directMatch?.version === parsedKey.version || manifestScope,
          );

          entries.push({
            ecosystem: 'nodejs',
            name: parsedKey.name,
            resolvedVersion: parsedKey.version,
            classification: isDirect ? 'direct' : 'transitive',
            scope: directMatch?.scope ?? manifestScope ?? 'production',
            lockfilePath,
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

    // Attach collected transitive parent chains in pnpm-lock.yaml
    for (let i = 0; i < entries.length; i += 1) {
      const entry = entries[i];
      if (entry.classification === 'transitive') {
        const parents = [...(pnpmParentMap.get(entry.name.toLowerCase()) ?? [])].slice(0, 8);
        if (parents.length > 0) {
          entries[i] = {...entry, parentPackages: parents};
        }
      }
    }

    // Add direct entries if packages: section was omitted or sparse
    for (const [lowerName, info] of directPackages.entries()) {
      const dedupeKey = `${lowerName}@${info.version}`;
      if (!seen.has(dedupeKey)) {
        seen.add(dedupeKey);
        entries.push({
          ecosystem: 'nodejs',
          name: lowerName,
          resolvedVersion: info.version,
          classification: 'direct',
          scope: info.scope,
          lockfilePath,
        });
      }
    }

    if (entries.length === 0 && !content.includes('lockfileVersion')) {
      warnings.push(`Could not recognize pnpm-lock.yaml format in ${lockfilePath}.`);
    }

    return entries;
  }

  private parseYarnLock(
    lockfilePath: string,
    content: string,
    directScopes: Map<string, DependencyScope>,
    warnings: string[],
  ): ParsedLockfileEntry[] {
    const entries: ParsedLockfileEntry[] = [];
    const seen = new Set<string>();
    const lines = content.split(/\r?\n/);

    let currentNames: string[] = [];

    for (const rawLine of lines) {
      if (!rawLine.trim() || rawLine.trim().startsWith('#')) continue;
      const indent = rawLine.length - rawLine.trimStart().length;
      const trimmed = rawLine.trim();

      if (indent === 0 && trimmed.endsWith(':')) {
        if (trimmed === '__metadata:') {
          currentNames = [];
          continue;
        }
        const header = trimmed.slice(0, -1);
        const specs = header.split(',').map((s) => s.trim().replace(/^["']|["']$/g, ''));
        const names = new Set<string>();
        for (const spec of specs) {
          const idx = spec.lastIndexOf('@');
          if (idx > 0) {
            const rawName = spec.slice(0, idx);
            // Strip Berry protocol prefix like @npm: if present
            const cleanName = rawName.replace(/@(npm|workspace|patch|portal)$/, '');
            if (cleanName) names.add(cleanName);
          }
        }
        currentNames = [...names];
        continue;
      }

      if (indent >= 2 && currentNames.length > 0) {
        const verMatch = /^version(?::|\s)\s*["']?([^"'\s]+)["']?/.exec(trimmed);
        if (verMatch) {
          const resolvedVersion = verMatch[1];
          for (const name of currentNames) {
            const dedupeKey = `${name.toLowerCase()}@${resolvedVersion}`;
            if (seen.has(dedupeKey)) continue;
            seen.add(dedupeKey);
            const directScope = directScopes.get(name.toLowerCase());
            entries.push({
              ecosystem: 'nodejs',
              name,
              resolvedVersion,
              classification: directScope ? 'direct' : 'transitive',
              scope: directScope ?? 'production',
              lockfilePath,
            });
          }
          currentNames = [];
        }
      }
    }

    if (entries.length === 0 && content.trim().length > 0) {
      warnings.push(`No dependency entries parsed from ${lockfilePath}.`);
    }

    return entries;
  }

  private parseNuGetPackagesLock(
    lockfilePath: string,
    content: string,
    warnings: string[],
  ): ParsedLockfileEntry[] {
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
            name,
            resolvedVersion: info.resolved,
            classification: isDirect ? 'direct' : 'transitive',
            scope: 'production',
            lockfilePath,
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

function extractXmlPackageElements(
  xml: string,
  tagName: string,
): Array<{
  include: string | null;
  version: string | null;
  versionOverride: string | null;
  privateAssetsAll: boolean;
}> {
  const results: Array<{
    include: string | null;
    version: string | null;
    versionOverride: string | null;
    privateAssetsAll: boolean;
  }> = [];

  const elementRegex = new RegExp(
    `<${tagName}\\b([^>]*?)(?:/>|>([\\s\\S]*?)</${tagName}>)`,
    'gi',
  );

  let match: RegExpExecArray | null;
  while ((match = elementRegex.exec(xml)) !== null) {
    const attrs = match[1] ?? '';
    const inner = match[2] ?? '';

    const include =
      readXmlAttr(attrs, 'Include') ?? readXmlAttr(attrs, 'Update');
    const attrVersion = readXmlAttr(attrs, 'Version');
    const attrVersionOverride = readXmlAttr(attrs, 'VersionOverride');
    const attrPrivateAssets = readXmlAttr(attrs, 'PrivateAssets');

    const innerVersionMatch = /<Version>\s*([^<]+?)\s*<\/Version>/i.exec(inner);
    const innerOverrideMatch = /<VersionOverride>\s*([^<]+?)\s*<\/VersionOverride>/i.exec(
      inner,
    );
    const innerPrivateMatch = /<PrivateAssets>\s*([^<]+?)\s*<\/PrivateAssets>/i.exec(
      inner,
    );

    const privateAssetsVal = (attrPrivateAssets ?? innerPrivateMatch?.[1] ?? '').toLowerCase();

    results.push({
      include: include?.trim() ?? null,
      version: (attrVersion ?? innerVersionMatch?.[1])?.trim() ?? null,
      versionOverride: (attrVersionOverride ?? innerOverrideMatch?.[1])?.trim() ?? null,
      privateAssetsAll: privateAssetsVal.includes('all'),
    });
  }

  return results;
}

function readXmlAttr(attrs: string, name: string): string | null {
  const regex = new RegExp(`\\b${name}\\s*=\\s*["']([^"']+)["']`, 'i');
  return regex.exec(attrs)?.[1] ?? null;
}
