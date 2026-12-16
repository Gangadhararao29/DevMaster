export enum DetectionStatus {
  Installed = 'installed',
  Missing = 'missing',
  Unknown = 'unknown',
  Unhealthy = 'unhealthy',
  Conflict = 'conflict',
}

export type DetectedVersionKind = 'sdk' | 'runtime' | 'cli';

export type RuntimeHealthState = 'healthy' | 'degraded' | 'unhealthy' | 'unknown';

export interface DetectedVersion {
  readonly version: string;
  readonly path: string;
  readonly isActive: boolean;
  readonly kind: DetectedVersionKind;
  readonly runtimeName?: string;
  readonly source?: 'path' | 'known-location' | 'version-manager';
  readonly versionManager?: string;
  readonly installSource?: string;
  readonly architecture?: string;
}

export interface PathResolutionSummary {
  readonly onPath: boolean;
  readonly resolvedPath: string | null;
  readonly shadowedPaths: readonly string[];
}

export interface DetectionResult {
  readonly toolId: string;
  readonly displayName: string;
  readonly status: DetectionStatus;
  readonly versions: readonly DetectedVersion[];
  readonly activeVersion: string | null;
  readonly activePath: string | null;
  readonly detectionMethod: string;
  readonly warnings: readonly string[];
  readonly installPaths?: readonly string[];
  readonly versionManager?: string | null;
  readonly installSource?: string | null;
  readonly architecture?: string | null;
  readonly runtimeHealth?: RuntimeHealthState;
  readonly pathResolution?: PathResolutionSummary;
}
