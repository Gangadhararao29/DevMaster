export type DetectorKind = 'generic' | 'dotnet' | 'nodejs';
export type InstallStrategy = 'winget' | 'npm-global';

export interface ToolDefinition {
  readonly id: string;
  readonly displayName: string;
  readonly executables: readonly string[];
  readonly versionArgs: readonly string[];
  readonly parsePattern: string;
  readonly knownInstallLocations: readonly string[];
  readonly wingetPackageId: string;
  readonly detectorKind: DetectorKind;
  readonly installStrategy?: InstallStrategy;
  readonly installArgs?: readonly string[];
  readonly storeAliasErrorPattern?: string;
}
