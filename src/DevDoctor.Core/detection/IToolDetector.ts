import type {DetectionResult} from '../models/DetectionResult.ts';
import type {ToolDefinition} from '../models/ToolDefinition.ts';

export interface IToolDetector {
  supports(tool: ToolDefinition): boolean;
  detect(tool: ToolDefinition): Promise<DetectionResult>;
}
