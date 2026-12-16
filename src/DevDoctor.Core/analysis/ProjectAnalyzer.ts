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
  readonly requiredKind: 'dotnet-global-json' | 'dotnet-tfm' | 'semver-range' | 'presence';
  readonly rollForward?: string;
  readonly allowPrerelease?: boolean;
  readonly explanation?: string;
  readonly suggestedResolution?: string;
}

export interface RequirementCheckRow {
  readonly requirement: ProjectRequirement;
  readonly toolStatus: DetectionStatus;
  readonly installedVersion: string | null;
  readonly matchingPath: string | null;
  readonly status: RequirementStatus;
  readonly summary: string;
  readonly explanation: string;
  readonly suggestedResolution: string | null;
}

export interface ProjectAnalysisReport {
  readonly projectPath: string;
  readonly projectName: string;
  readonly analyzedAt: string;
  readonly detectedFiles: readonly string[];
  readonly technologies: readonly string[];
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
  '.venv',
  'venv',
  '__pycache__',
  'target',
  '.gradle',
]);

const MAX_TRAVERSAL_DEPTH = 3;
const MAX_MANIFEST_SIZE_BYTES = 512 * 1024;
const MAX_MANIFEST_FILES = 200;

const EXACT_MANIFEST_FILES = new Set([
  'global.json',
  'directory.build.props',
  'package.json',
  'package-lock.json',
  'pnpm-lock.yaml',
  'yarn.lock',
  '.nvmrc',
  '.node-version',
  'angular.json',
  'pyproject.toml',
  'requirements.txt',
  '.python-version',
  'dockerfile',
  'compose.yaml',
  'compose.yml',
  'docker-compose.yaml',
  'docker-compose.yml',
  'chart.yaml',
  'pom.xml',
  'build.gradle',
  'build.gradle.kts',
  'gradle-wrapper.properties',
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

    const warnings: string[] = [];
    const manifests = await this.findManifestFiles(normalizedRoot, warnings);
    const requirements: ProjectRequirement[] = [];
    const techSet = new Set<string>();

    for (const manifest of manifests) {
      const fileSize = await this.fs.getFileSize(manifest.fullPath);
      if (fileSize !== null && fileSize > MAX_MANIFEST_SIZE_BYTES) {
        warnings.push(
          `Skipped ${manifest.relativePath} (${Math.round(fileSize / 1024)} KB exceeds ${MAX_MANIFEST_SIZE_BYTES / 1024} KB limit).`,
        );
        continue;
      }

      const content = await this.fs.readTextFile(manifest.fullPath);
      if (content === null) {
        warnings.push(`Could not read ${manifest.relativePath}.`);
        continue;
      }

      const lowerName = manifest.fileName.toLowerCase();

      if (lowerName === 'global.json') {
        techSet.add('.NET');
        this.parseGlobalJson(manifest.relativePath, content, requirements, warnings);
      } else if (lowerName.endsWith('.csproj')) {
        techSet.add('.NET');
        this.parseCsproj(manifest.relativePath, content, requirements, warnings);
      } else if (lowerName.endsWith('.sln')) {
        techSet.add('.NET');
      } else if (lowerName === 'directory.build.props') {
        techSet.add('.NET');
        this.parseDirectoryBuildProps(manifest.relativePath, content, requirements, warnings);
      } else if (lowerName === 'package.json') {
        techSet.add('Node.js');
        this.parsePackageJson(manifest.relativePath, content, requirements, warnings, techSet);
      } else if (lowerName === 'package-lock.json') {
        techSet.add('npm');
      } else if (lowerName === 'pnpm-lock.yaml') {
        techSet.add('pnpm');
        this.addToolPresenceRequirement(
          requirements,
          'pnpm',
          'pnpm',
          manifest.relativePath,
          '*',
          'Lockfile indicates pnpm package manager usage.',
          'Install pnpm (for example via corepack enable or winget install pnpm.pnpm).',
        );
      } else if (lowerName === 'yarn.lock') {
        techSet.add('Yarn');
        this.addToolPresenceRequirement(
          requirements,
          'yarn',
          'Yarn',
          manifest.relativePath,
          '*',
          'Lockfile indicates Yarn package manager usage.',
          'Install Yarn (for example via corepack enable).',
        );
      } else if (lowerName === '.nvmrc' || lowerName === '.node-version') {
        techSet.add('Node.js');
        this.parseNodeVersionFile(manifest.relativePath, content, requirements);
      } else if (lowerName === 'angular.json') {
        techSet.add('Angular');
        if (!requirements.some((r) => r.toolId === 'angular-cli' && r.sourceFile === manifest.relativePath)) {
          this.addToolPresenceRequirement(
            requirements,
            'angular-cli',
            'Angular CLI',
            manifest.relativePath,
            '*',
            'Workspace contains angular.json configuration.',
            'Install Angular CLI globally with npm install -g @angular/cli.',
          );
        }
      } else if (lowerName === 'pyproject.toml') {
        techSet.add('Python');
        this.parsePyprojectToml(manifest.relativePath, content, requirements, warnings);
      } else if (lowerName === 'requirements.txt') {
        techSet.add('Python');
        this.parseRequirementsTxt(manifest.relativePath, content, requirements);
      } else if (lowerName === '.python-version') {
        techSet.add('Python');
        this.parsePythonVersionFile(manifest.relativePath, content, requirements);
      } else if (lowerName === 'dockerfile') {
        techSet.add('Docker');
        this.parseDockerfile(manifest.relativePath, content, requirements, techSet);
      } else if (
        lowerName === 'compose.yaml' ||
        lowerName === 'compose.yml' ||
        lowerName === 'docker-compose.yaml' ||
        lowerName === 'docker-compose.yml'
      ) {
        techSet.add('Docker');
        this.addToolPresenceRequirement(
          requirements,
          'docker',
          'Docker',
          manifest.relativePath,
          '*',
          'Docker Compose definition requires Docker engine and Compose CLI.',
          'Install Docker Desktop and verify the Docker daemon is running.',
        );
      } else if (lowerName === 'chart.yaml') {
        techSet.add('Helm');
        techSet.add('Kubernetes');
        this.addToolPresenceRequirement(
          requirements,
          'helm',
          'Helm',
          manifest.relativePath,
          '*',
          'Helm Chart.yaml detected.',
          'Install Helm CLI (winget install Helm.Helm) to package or deploy charts.',
        );
      } else if (lowerName === 'pom.xml') {
        techSet.add('Java');
        techSet.add('Maven');
        this.parsePomXml(manifest.relativePath, content, requirements, warnings);
      } else if (lowerName === 'build.gradle' || lowerName === 'build.gradle.kts') {
        techSet.add('Java');
        techSet.add('Gradle');
        this.parseGradleBuild(manifest.relativePath, content, requirements);
      } else if (lowerName === 'gradle-wrapper.properties') {
        techSet.add('Java');
        techSet.add('Gradle');
        this.parseGradleWrapper(manifest.relativePath, content, requirements);
      } else if (lowerName.endsWith('.yaml') || lowerName.endsWith('.yml')) {
        if (this.isKubernetesManifest(content)) {
          techSet.add('Kubernetes');
          this.addToolPresenceRequirement(
            requirements,
            'kubectl',
            'kubectl',
            manifest.relativePath,
            '*',
            'Kubernetes resource manifest detected (apiVersion + kind).',
            'Install kubectl (winget install Kubernetes.kubectl) for cluster operations.',
          );
        }
      }
    }

    const dedupedRequirements = this.deduplicateRequirements(requirements);
    const checks = dedupedRequirements.map((req) => this.evaluateRequirement(req, detections));
    const ready = checks.every((c) => c.status === 'satisfied');

    const segments = normalizedRoot.split(/[\\/]+/).filter(Boolean);
    const projectName = segments[segments.length - 1] ?? normalizedRoot;

    return {
      projectPath: normalizedRoot,
      projectName,
      analyzedAt: new Date().toISOString(),
      detectedFiles: manifests.map((m) => m.relativePath),
      technologies: [...techSet].sort((a, b) => a.localeCompare(b)),
      requirements: dedupedRequirements,
      checks,
      ready,
      warnings,
    };
  }

  private async findManifestFiles(
    root: string,
    warnings: string[],
  ): Promise<Array<{fileName: string; relativePath: string; fullPath: string}>> {
    const found: Array<{fileName: string; relativePath: string; fullPath: string}> = [];
    const visitedDirs = new Set<string>();

    const walk = async (dir: string, relPrefix: string, depth: number): Promise<void> => {
      if (depth > MAX_TRAVERSAL_DEPTH || found.length >= MAX_MANIFEST_FILES) {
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
        if (found.length >= MAX_MANIFEST_FILES) {
          warnings.push(`Reached manifest traversal cap (${MAX_MANIFEST_FILES} files).`);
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
          const isK8sCandidate =
            (lower.endsWith('.yaml') || lower.endsWith('.yml')) &&
            (relPrefix.toLowerCase().includes('k8s') ||
              relPrefix.toLowerCase().includes('kubernetes') ||
              relPrefix.toLowerCase().includes('manifests') ||
              relPrefix.toLowerCase().includes('deploy'));

          if (
            EXACT_MANIFEST_FILES.has(lower) ||
            lower.endsWith('.csproj') ||
            lower.endsWith('.sln') ||
            isK8sCandidate
          ) {
            found.push({fileName: entry, relativePath, fullPath});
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
      const rollForward = parsed.sdk?.rollForward ?? 'latestPatch';
      requirements.push({
        id: `dotnet:${relativePath}`,
        toolId: 'dotnet',
        displayName: '.NET SDK',
        sourceFile: relativePath,
        requiredExpression: version,
        requiredKind: 'dotnet-global-json',
        rollForward,
        allowPrerelease: parsed.sdk?.allowPrerelease ?? true,
        explanation: `global.json pins .NET SDK ${version} with rollForward policy "${rollForward}".`,
        suggestedResolution: `Install .NET SDK ${version} (or compatible per ${rollForward}).`,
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
    this.extractTargetFrameworks(relativePath, content, requirements, warnings);
  }

  private parseDirectoryBuildProps(
    relativePath: string,
    content: string,
    requirements: ProjectRequirement[],
    warnings: string[],
  ): void {
    this.extractTargetFrameworks(relativePath, content, requirements, warnings);
  }

  private extractTargetFrameworks(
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
          explanation: `Project targets "${tfm}", requiring .NET SDK ${major}.${minor} or newer.`,
          suggestedResolution: `Install .NET SDK ${major}.0 or later via WinGet (Microsoft.DotNet.SDK.10).`,
        });
      } else if (/^(netcoreapp\d+\.\d+|net\d{2,3}|netstandard\d+\.\d+)$/i.test(tfm)) {
        warnings.push(
          `Legacy TargetFramework "${tfm}" detected in ${relativePath}; verify legacy runtime/targeting pack support.`,
        );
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
    techSet: Set<string>,
  ): void {
    try {
      const parsed = JSON.parse(content) as {
        engines?: {node?: string; npm?: string};
        packageManager?: string;
        workspaces?: unknown;
        dependencies?: Record<string, string>;
        devDependencies?: Record<string, string>;
      };

      if (parsed.workspaces) {
        techSet.add('Workspaces');
      }

      if (parsed.engines?.node) {
        requirements.push({
          id: `nodejs:${relativePath}:engines`,
          toolId: 'nodejs',
          displayName: 'Node.js',
          sourceFile: relativePath,
          requiredExpression: parsed.engines.node.trim(),
          requiredKind: 'semver-range',
          explanation: `package.json engines.node requires ${parsed.engines.node.trim()}.`,
          suggestedResolution: `Install or switch to a Node.js version matching ${parsed.engines.node.trim()}.`,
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
          explanation: `package.json engines.npm requires ${parsed.engines.npm.trim()}.`,
          suggestedResolution: `Upgrade npm to match ${parsed.engines.npm.trim()}.`,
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
            explanation: `packageManager field declares npm@${npmVer}.`,
            suggestedResolution: `Install npm >=${npmVer} (npm install -g npm@${npmVer}).`,
          });
        }
      } else if (parsed.packageManager?.startsWith('pnpm@')) {
        techSet.add('pnpm');
        const pnpmVer = parsed.packageManager.slice('pnpm@'.length).split('+')[0]?.trim();
        this.addToolPresenceRequirement(
          requirements,
          'pnpm',
          'pnpm',
          relativePath,
          pnpmVer ? `>=${pnpmVer}` : '*',
          `packageManager declares ${parsed.packageManager}.`,
          'Install or activate pnpm via corepack enable.',
        );
      } else if (parsed.packageManager?.startsWith('yarn@')) {
        techSet.add('Yarn');
        const yarnVer = parsed.packageManager.slice('yarn@'.length).split('+')[0]?.trim();
        this.addToolPresenceRequirement(
          requirements,
          'yarn',
          'Yarn',
          relativePath,
          yarnVer ? `>=${yarnVer}` : '*',
          `packageManager declares ${parsed.packageManager}.`,
          'Install or activate Yarn via corepack enable.',
        );
      }

      const allDeps = {
        ...(parsed.dependencies ?? {}),
        ...(parsed.devDependencies ?? {}),
      };
      if (allDeps.react || allDeps['react-dom']) {
        techSet.add('React');
      }
      if (allDeps.vue) {
        techSet.add('Vue');
      }
      const angularCliVer = allDeps['@angular/cli'];
      const angularCoreVer = allDeps['@angular/core'];
      if (angularCliVer || angularCoreVer) {
        techSet.add('Angular');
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
          explanation: `Angular dependency (${expr}) expects Angular CLI ${reqExpr}.`,
          suggestedResolution: 'Install Angular CLI globally with npm install -g @angular/cli.',
        });
      }
    } catch {
      warnings.push(`Invalid JSON in ${relativePath}.`);
    }
  }

  private parseNodeVersionFile(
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
      explanation: `${relativePath} specifies Node.js "${line}".`,
      suggestedResolution: `Install or switch to Node.js ${line}.`,
    });
  }

  private parsePyprojectToml(
    relativePath: string,
    content: string,
    requirements: ProjectRequirement[],
    warnings: string[],
  ): void {
    const reqPyMatch = /requires-python\s*=\s*["']([^"']+)["']/i.exec(content);
    const poetryPyMatch = /^\s*python\s*=\s*["']([^"']+)["']/m.exec(content);
    const expr = (reqPyMatch?.[1] ?? poetryPyMatch?.[1])?.trim();

    if (expr) {
      requirements.push({
        id: `python:${relativePath}`,
        toolId: 'python',
        displayName: 'Python',
        sourceFile: relativePath,
        requiredExpression: expr,
        requiredKind: 'semver-range',
        explanation: `${relativePath} requires Python ${expr}.`,
        suggestedResolution: `Install Python satisfying ${expr} (e.g., Python.Python.3.12 via WinGet).`,
      });
    } else if (/\[project\]|\[tool\.poetry\]|\[build-system\]/i.test(content)) {
      this.addToolPresenceRequirement(
        requirements,
        'python',
        'Python',
        relativePath,
        '*',
        'Python project metadata found in pyproject.toml.',
        'Install Python 3.12 via WinGet.',
      );
    } else {
      warnings.push(`Could not detect Python version constraints in ${relativePath}.`);
    }
  }

  private parseRequirementsTxt(
    relativePath: string,
    content: string,
    requirements: ProjectRequirement[],
  ): void {
    const hasPackages = content
      .split(/\r?\n/)
      .some((line) => line.trim().length > 0 && !line.trim().startsWith('#'));
    if (!hasPackages) {
      return;
    }
    this.addToolPresenceRequirement(
      requirements,
      'python',
      'Python',
      relativePath,
      '*',
      'Python dependencies declared in requirements.txt.',
      'Install Python 3.12 via WinGet.',
    );
  }

  private parsePythonVersionFile(
    relativePath: string,
    content: string,
    requirements: ProjectRequirement[],
  ): void {
    const line = content
      .split(/\r?\n/)
      .map((l) => l.trim())
      .find((l) => l.length > 0 && !l.startsWith('#'));
    if (!line) return;

    const versionToken = line.replace(/^python-/i, '');
    requirements.push({
      id: `python:${relativePath}`,
      toolId: 'python',
      displayName: 'Python',
      sourceFile: relativePath,
      requiredExpression: versionToken,
      requiredKind: 'semver-range',
      explanation: `.python-version pins Python ${versionToken}.`,
      suggestedResolution: `Install Python ${versionToken}.`,
    });
  }

  private parseDockerfile(
    relativePath: string,
    content: string,
    requirements: ProjectRequirement[],
    techSet: Set<string>,
  ): void {
    this.addToolPresenceRequirement(
      requirements,
      'docker',
      'Docker',
      relativePath,
      '*',
      'Dockerfile present in repository; Docker is required to build container images.',
      'Install Docker Desktop and verify the Docker daemon is running.',
    );

    if (/FROM\s+[^\s]*dotnet\/sdk/i.test(content)) techSet.add('.NET');
    if (/FROM\s+[^\s]*node:/i.test(content)) techSet.add('Node.js');
    if (/FROM\s+[^\s]*python:/i.test(content)) techSet.add('Python');
    if (/FROM\s+[^\s]*(eclipse-temurin|openjdk|maven|gradle)/i.test(content)) techSet.add('Java');
  }

  private parsePomXml(
    relativePath: string,
    content: string,
    requirements: ProjectRequirement[],
    warnings: string[],
  ): void {
    const versionMatch =
      /<(?:java\.version|maven\.compiler\.release|maven\.compiler\.source|maven\.compiler\.target)>\s*([^<]+?)\s*<\/(?:java\.version|maven\.compiler\.release|maven\.compiler\.source|maven\.compiler\.target)>/i.exec(
        content,
      );
    const expr = versionMatch?.[1]?.trim();
    if (expr && /^\d+(\.\d+)?$/.test(expr)) {
      this.addToolPresenceRequirement(
        requirements,
        'java',
        'Java JDK',
        relativePath,
        `>=${expr}`,
        `pom.xml configures Java ${expr}.`,
        `Install JDK ${expr} (e.g., EclipseTemurin.${expr}.JDK) and Maven.`,
      );
    } else if (/<project[\s>]/i.test(content)) {
      this.addToolPresenceRequirement(
        requirements,
        'java',
        'Java JDK',
        relativePath,
        '*',
        'Maven pom.xml project detected.',
        'Install a Java JDK and Maven.',
      );
    } else {
      warnings.push(`Malformed or empty pom.xml at ${relativePath}.`);
    }
  }

  private parseGradleBuild(
    relativePath: string,
    content: string,
    requirements: ProjectRequirement[],
  ): void {
    const langMatch =
      /(?:JavaLanguageVersion\.of|jvmToolchain)\(\s*(\d+)\s*\)|sourceCompatibility\s*=\s*['"]?(?:JavaVersion\.VERSION_)?(\d+(?:_\d+)?)['"]?/i.exec(
        content,
      );
    const rawVer = (langMatch?.[1] ?? langMatch?.[2])?.replace('_', '.');
    this.addToolPresenceRequirement(
      requirements,
      'java',
      'Java JDK',
      relativePath,
      rawVer ? `>=${rawVer}` : '*',
      rawVer
        ? `Gradle build targets Java ${rawVer}.`
        : 'Gradle build file detected.',
      'Install a compatible Java JDK and run with Gradle or ./gradlew.',
    );
  }

  private parseGradleWrapper(
    relativePath: string,
    content: string,
    requirements: ProjectRequirement[],
  ): void {
    const match = /distributionUrl=.*gradle-([0-9.]+)-(?:bin|all)\.zip/i.exec(content);
    const gradleVer = match?.[1];
    this.addToolPresenceRequirement(
      requirements,
      'gradle',
      'Gradle',
      relativePath,
      gradleVer ?? '*',
      gradleVer
        ? `Gradle wrapper specifies Gradle ${gradleVer}.`
        : 'Gradle wrapper properties detected.',
      'Use the project Gradle wrapper (gradlew.bat / ./gradlew).',
    );
  }

  private isKubernetesManifest(content: string): boolean {
    return (
      /^\s*apiVersion:\s*\S+/m.test(content) &&
      /^\s*kind:\s*(Deployment|Service|Pod|StatefulSet|DaemonSet|Ingress|ConfigMap|Job|CronJob)\b/m.test(
        content,
      )
    );
  }

  private addToolPresenceRequirement(
    requirements: ProjectRequirement[],
    toolId: string,
    displayName: string,
    sourceFile: string,
    requiredExpression: string,
    explanation: string,
    suggestedResolution: string,
  ): void {
    requirements.push({
      id: `${toolId}:${sourceFile}`,
      toolId,
      displayName,
      sourceFile,
      requiredExpression,
      requiredKind: 'presence',
      explanation,
      suggestedResolution,
    });
  }

  private deduplicateRequirements(
    requirements: readonly ProjectRequirement[],
  ): ProjectRequirement[] {
    const seen = new Set<string>();
    const result: ProjectRequirement[] = [];
    for (const req of requirements) {
      if (seen.has(req.id)) continue;
      seen.add(req.id);
      result.push(req);
    }
    return result;
  }

  private evaluateRequirement(
    req: ProjectRequirement,
    detections: readonly DetectionResult[],
  ): RequirementCheckRow {
    const baseExplanation = req.explanation ?? `${req.sourceFile} declares ${req.displayName} ${req.requiredExpression}.`;
    const detection = detections.find((d) => d.toolId === req.toolId);
    if (!detection) {
      return {
        requirement: req,
        toolStatus: DetectionStatus.Unknown,
        installedVersion: null,
        matchingPath: null,
        status: 'unknown',
        summary: `${req.displayName} is not scanned automatically; verify ${req.requiredExpression} manually.`,
        explanation: baseExplanation,
        suggestedResolution:
          req.suggestedResolution ?? `Verify ${req.displayName} (${req.requiredExpression}) is available on PATH.`,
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
        explanation: baseExplanation,
        suggestedResolution:
          req.suggestedResolution ?? `Inspect ${req.displayName} installation and re-run probe.`,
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
        explanation: baseExplanation,
        suggestedResolution:
          req.suggestedResolution ?? `Install ${req.displayName} to satisfy ${req.requiredExpression}.`,
      };
    }

    if (detection.status === DetectionStatus.Unhealthy) {
      return {
        requirement: req,
        toolStatus: detection.status,
        installedVersion: detection.activeVersion,
        matchingPath: detection.activePath,
        status: 'mismatch',
        summary: detection.warnings[0] ?? `${req.displayName} is unhealthy and requires repair.`,
        explanation: baseExplanation,
        suggestedResolution:
          req.suggestedResolution ?? `Repair or reinstall ${req.displayName}.`,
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
        explanation: baseExplanation,
        suggestedResolution:
          req.suggestedResolution ?? `Install a ${req.displayName} SDK satisfying ${req.requiredExpression}.`,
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
        explanation: baseExplanation,
        suggestedResolution: preferred.isActive
          ? null
          : `Add ${preferred.path} to PATH or activate ${preferred.version} in your version manager.`,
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
      explanation: baseExplanation,
      suggestedResolution:
        req.suggestedResolution ?? `Install or switch ${req.displayName} to satisfy ${req.requiredExpression}.`,
    };
  }

  private versionMatchesRequirement(
    version: string,
    req: ProjectRequirement,
  ): boolean {
    if (req.requiredKind === 'presence') {
      return req.requiredExpression === '*'
        ? true
        : satisfiesRange(version, req.requiredExpression);
    }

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
