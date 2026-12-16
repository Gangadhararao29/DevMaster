export enum DetectionStatus {
  Installed = 'installed',
  Missing = 'missing',
  Unknown = 'unknown',
}

export type DetectedVersionKind = 'sdk' | 'runtime' | 'cli';

export interface DetectedVersion {
  readonly version: string;
  readonly path: string;
  readonly isActive: boolean;
  readonly kind: DetectedVersionKind;
  readonly runtimeName?: string;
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
}
