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

interface StatusIndicatorProps {
  readonly state: SemanticState;
  readonly label?: string;
  readonly variant?: 'badge' | 'inline';
}

export function StatusIndicator({
  state,
  label,
  variant = 'badge',
}: StatusIndicatorProps) {
  const inline = variant === 'inline';

  switch (state) {
    case 'installed':
    case 'satisfied':
    case 'verified':
    case 'healthy': {
      const text =
        label ??
        (state === 'verified'
          ? 'Verified'
          : state === 'satisfied'
            ? 'Satisfied'
            : state === 'healthy'
              ? 'Healthy'
              : 'Installed');
      return (
        <span
          className={
            inline
              ? 'inline-flex items-center gap-1.5 text-xs font-medium text-emerald-700 whitespace-nowrap'
              : 'inline-flex items-center gap-1.5 px-2 py-0.5 rounded border border-emerald-200/80 bg-emerald-50/70 text-[11px] font-medium text-emerald-800 whitespace-nowrap'
          }
        >
          <CheckCircle2 className="w-3.5 h-3.5 text-emerald-600 shrink-0" aria-hidden="true" />
          <span>{text}</span>
        </span>
      );
    }
    case 'mismatch':
    case 'warning':
    case 'conflict':
    case 'degraded': {
      const text =
        label ??
        (state === 'mismatch'
          ? 'Mismatch'
          : state === 'conflict'
            ? 'Conflict'
            : state === 'degraded'
              ? 'Degraded'
              : 'Warning');
      return (
        <span
          className={
            inline
              ? 'inline-flex items-center gap-1.5 text-xs font-medium text-amber-700 whitespace-nowrap'
              : 'inline-flex items-center gap-1.5 px-2 py-0.5 rounded border border-amber-200/90 bg-amber-50/80 text-[11px] font-medium text-amber-800 whitespace-nowrap'
          }
        >
          <AlertTriangle className="w-3.5 h-3.5 text-amber-600 shrink-0" aria-hidden="true" />
          <span>{text}</span>
        </span>
      );
    }
    case 'missing':
    case 'failed':
    case 'unhealthy': {
      const text =
        label ??
        (state === 'failed'
          ? 'Failed'
          : state === 'unhealthy'
            ? 'Unhealthy'
            : 'Missing');
      return (
        <span
          className={
            inline
              ? 'inline-flex items-center gap-1.5 text-xs font-medium text-red-700 whitespace-nowrap'
              : 'inline-flex items-center gap-1.5 px-2 py-0.5 rounded border border-red-200/90 bg-red-50/80 text-[11px] font-medium text-red-800 whitespace-nowrap'
          }
        >
          {state === 'unhealthy' ? (
            <AlertOctagon className="w-3.5 h-3.5 text-red-600 shrink-0" aria-hidden="true" />
          ) : (
            <XCircle className="w-3.5 h-3.5 text-red-600 shrink-0" aria-hidden="true" />
          )}
          <span>{text}</span>
        </span>
      );
    }
    case 'running':
      return (
        <span
          className={
            inline
              ? 'inline-flex items-center gap-1.5 text-xs font-medium text-sky-700 whitespace-nowrap'
              : 'inline-flex items-center gap-1.5 px-2 py-0.5 rounded border border-sky-200/90 bg-sky-50/80 text-[11px] font-medium text-sky-800 whitespace-nowrap'
          }
        >
          <Loader2 className="w-3.5 h-3.5 text-sky-600 animate-spin shrink-0" aria-hidden="true" />
          <span>{label ?? 'Running'}</span>
        </span>
      );
    default: {
      const text =
        label ??
        (state === 'pending-approval'
          ? 'Planned'
          : state === 'cancelled'
            ? 'Cancelled'
            : state === 'investigation-required'
              ? 'Investigate'
              : 'Unknown');
      return (
        <span
          className={
            inline
              ? 'inline-flex items-center gap-1.5 text-xs font-medium text-slate-600 whitespace-nowrap'
              : 'inline-flex items-center gap-1.5 px-2 py-0.5 rounded border border-slate-200 bg-slate-100/70 text-[11px] font-medium text-slate-700 whitespace-nowrap'
          }
        >
          <HelpCircle className="w-3.5 h-3.5 text-slate-500 shrink-0" aria-hidden="true" />
          <span>{text}</span>
        </span>
      );
    }
  }
}
