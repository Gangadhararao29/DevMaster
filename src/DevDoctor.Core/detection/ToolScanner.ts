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

export class ToolScanner {
  private readonly catalogue: readonly ToolDefinition[];
  private readonly detectors: readonly IToolDetector[];

  constructor(
    processRunner: IProcessRunner,
    fs: IFileSystem,
    env: IEnvironmentProvider,
    catalogue: readonly ToolDefinition[] = BUILTIN_TOOL_CATALOGUE,
  ) {
    this.catalogue = catalogue;
    this.detectors = [
      new DotNetToolDetector(processRunner, fs, env),
      new NodeToolDetector(processRunner, fs, env),
      new GenericToolDetector(processRunner, fs, env),
    ];
  }

  async scanAll(): Promise<DetectionResult[]> {
    const results: DetectionResult[] = [];
    for (const tool of this.catalogue) {
      const detector = this.detectors.find((d) => d.supports(tool));
      if (!detector) {
        throw new Error(`No detector registered for tool "${tool.id}" (${tool.detectorKind}).`);
      }
      results.push(await detector.detect(tool));
    }
    return results;
  }

  async scanTool(toolId: string): Promise<DetectionResult> {
    const tool = this.catalogue.find((t) => t.id === toolId);
    if (!tool) {
      throw new Error(`Unknown tool "${toolId}" in catalogue.`);
    }
    const detector = this.detectors.find((d) => d.supports(tool));
    if (!detector) {
      throw new Error(`No detector registered for tool "${tool.id}".`);
    }
    return detector.detect(tool);
  }
}
