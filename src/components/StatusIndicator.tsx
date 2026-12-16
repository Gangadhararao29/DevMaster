import {
  AlertOctagon,
  AlertTriangle,
  CheckCircle2,
  HelpCircle,
  Loader2,
  XCircle,
} from 'lucide-react';

export type SemanticState =
  | 'installed'
  | 'satisfied'
  | 'verified'
  | 'healthy'
  | 'missing'
  | 'mismatch'
  | 'unhealthy'
  | 'conflict'
  | 'degraded'
  | 'failed'
  | 'cancelled'
  | 'unknown'
  | 'warning'
  | 'running'
  | 'pending-approval'
  | 'investigation-required';

export function StatusIndicator({state, label}: {state: SemanticState; label?: string}) {
  switch (state) {
    case 'installed':
    case 'satisfied':
    case 'verified':
    case 'healthy':
      return (
        <span className="inline-flex items-center gap-1.5 text-xs font-medium text-emerald-700 whitespace-nowrap">
          <CheckCircle2 className="w-3.5 h-3.5 text-emerald-600 shrink-0" aria-hidden="true" />
          <span>
            {label ??
              (state === 'verified'
                ? 'Verified'
                : state === 'satisfied'
                  ? 'Satisfied'
                  : state === 'healthy'
                    ? 'Healthy'
                    : 'Installed')}
          </span>
        </span>
      );
    case 'mismatch':
    case 'warning':
    case 'conflict':
    case 'degraded':
      return (
        <span className="inline-flex items-center gap-1.5 text-xs font-medium text-amber-700 whitespace-nowrap">
          <AlertTriangle className="w-3.5 h-3.5 text-amber-600 shrink-0" aria-hidden="true" />
          <span>
            {label ??
              (state === 'mismatch'
                ? 'Mismatch'
                : state === 'conflict'
                  ? 'Conflict'
                  : state === 'degraded'
                    ? 'Degraded'
                    : 'Warning')}
          </span>
        </span>
      );
    case 'missing':
    case 'failed':
    case 'unhealthy':
      return (
        <span className="inline-flex items-center gap-1.5 text-xs font-medium text-red-700 whitespace-nowrap">
          {state === 'unhealthy' ? (
            <AlertOctagon className="w-3.5 h-3.5 text-red-600 shrink-0" aria-hidden="true" />
          ) : (
            <XCircle className="w-3.5 h-3.5 text-red-600 shrink-0" aria-hidden="true" />
          )}
          <span>
            {label ??
              (state === 'failed'
                ? 'Failed'
                : state === 'unhealthy'
                  ? 'Unhealthy'
                  : 'Missing')}
          </span>
        </span>
      );
    case 'running':
      return (
        <span className="inline-flex items-center gap-1.5 text-xs font-medium text-sky-700 whitespace-nowrap">
          <Loader2 className="w-3.5 h-3.5 text-sky-600 animate-spin shrink-0" aria-hidden="true" />
          <span>{label ?? 'Running'}</span>
        </span>
      );
    default:
      return (
        <span className="inline-flex items-center gap-1.5 text-xs font-medium text-slate-600 whitespace-nowrap">
          <HelpCircle className="w-3.5 h-3.5 text-slate-500 shrink-0" aria-hidden="true" />
          <span>
            {label ??
              (state === 'pending-approval'
                ? 'Awaiting Approval'
                : state === 'cancelled'
                  ? 'Cancelled'
                  : state === 'investigation-required'
                    ? 'Investigate'
                    : 'Unknown')}
          </span>
        </span>
      );
  }
}
