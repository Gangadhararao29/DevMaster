import type {
  IEnvironmentProvider,
  IFileSystem,
  IProcessRunner,
} from '../abstractions/EnvironmentAbstractions.ts';
import {BUILTIN_TOOL_CATALOGUE} from '../catalogue/tools.ts';
import type {DetectionResult} from '../models/DetectionResult.ts';
import type {ToolDefinition} from '../models/ToolDefinition.ts';
import {DotNetToolDetector} from './DotNetToolDetector.ts';
import {GenericToolDetector} from './GenericToolDetector.ts';
import type {IToolDetector} from './IToolDetector.ts';
import {NodeToolDetector} from './NodeToolDetector.ts';

export interface ToolScannerOptions {
  readonly catalogue?: readonly ToolDefinition[];
  readonly cacheTtlMs?: number;
}

export class ToolScanner {
  private readonly catalogue: readonly ToolDefinition[];
  private readonly detectors: readonly IToolDetector[];
  private readonly cacheTtlMs: number;
  private readonly cache = new Map<string, {result: DetectionResult; cachedAtMs: number}>();

  constructor(
    processRunner: IProcessRunner,
    fs: IFileSystem,
    env: IEnvironmentProvider,
    catalogueOrOptions: readonly ToolDefinition[] | ToolScannerOptions = BUILTIN_TOOL_CATALOGUE,
  ) {
    if (Array.isArray(catalogueOrOptions)) {
      this.catalogue = catalogueOrOptions;
      this.cacheTtlMs = 0;
    } else {
      const opts = catalogueOrOptions as ToolScannerOptions;
      this.catalogue = opts.catalogue ?? BUILTIN_TOOL_CATALOGUE;
      this.cacheTtlMs = opts.cacheTtlMs ?? 0;
    }

    this.detectors = [
      new DotNetToolDetector(processRunner, fs, env),
      new NodeToolDetector(processRunner, fs, env),
      new GenericToolDetector(processRunner, fs, env),
    ];
  }

  invalidate(toolId?: string): void {
    if (toolId) {
      this.cache.delete(toolId);
    } else {
      this.cache.clear();
    }
  }

  async scanAll(options: {forceRefresh?: boolean; nowMs?: number} = {}): Promise<DetectionResult[]> {
    const results: DetectionResult[] = [];
    for (const tool of this.catalogue) {
      results.push(await this.scanTool(tool.id, options));
    }
    return results;
  }

  async scanTool(
    toolId: string,
    options: {forceRefresh?: boolean; nowMs?: number} = {},
  ): Promise<DetectionResult> {
    const tool = this.catalogue.find((t) => t.id === toolId);
    if (!tool) {
      throw new Error(`Unknown tool "${toolId}" in catalogue.`);
    }

    const nowMs = options.nowMs ?? Date.now();
    if (this.cacheTtlMs > 0 && !options.forceRefresh) {
      const hit = this.cache.get(tool.id);
      if (hit && nowMs - hit.cachedAtMs < this.cacheTtlMs) {
        return hit.result;
      }
    }

    const detector = this.detectors.find((d) => d.supports(tool));
    if (!detector) {
      throw new Error(`No detector registered for tool "${tool.id}" (${tool.detectorKind}).`);
    }

    const result = await detector.detect(tool);
    if (this.cacheTtlMs > 0) {
      this.cache.set(tool.id, {result, cachedAtMs: nowMs});
    }
    return result;
  }
}
