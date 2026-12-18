export interface SystemHealth {
  app: string;
  version: string;
  milestone: string;
  port: number | null;
  dataDirectory: string;
  startedAtUtc: string;
}

export interface ProblemDetails {
  title?: string;
  status?: number;
  detail?: string;
}
