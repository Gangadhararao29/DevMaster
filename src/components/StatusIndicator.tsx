import {AlertTriangle, CheckCircle2, HelpCircle, XCircle} from 'lucide-react';

export type SemanticState =
  | 'installed'
  | 'satisfied'
  | 'verified'
  | 'missing'
  | 'mismatch'
  | 'failed'
  | 'unknown'
  | 'warning'
  | 'running'
  | 'pending-approval';

export function StatusIndicator({state, label}: {state: SemanticState; label?: string}) {
  switch (state) {
    case 'installed':
    case 'satisfied':
    case 'verified':
      return (
        <span className="inline-flex items-center gap-1.5 text-xs font-medium text-emerald-700 whitespace-nowrap">
          <CheckCircle2 className="w-3.5 h-3.5 text-emerald-600 shrink-0" aria-hidden="true" />
          <span>{label ?? (state === 'verified' ? 'Verified' : state === 'satisfied' ? 'Satisfied' : 'Installed')}</span>
        </span>
      );
    case 'mismatch':
    case 'warning':
      return (
        <span className="inline-flex items-center gap-1.5 text-xs font-medium text-amber-700 whitespace-nowrap">
          <AlertTriangle className="w-3.5 h-3.5 text-amber-600 shrink-0" aria-hidden="true" />
          <span>{label ?? (state === 'mismatch' ? 'Mismatch' : 'Warning')}</span>
        </span>
      );
    case 'missing':
    case 'failed':
      return (
        <span className="inline-flex items-center gap-1.5 text-xs font-medium text-red-700 whitespace-nowrap">
          <XCircle className="w-3.5 h-3.5 text-red-600 shrink-0" aria-hidden="true" />
          <span>{label ?? (state === 'failed' ? 'Failed' : 'Missing')}</span>
        </span>
      );
    default:
      return (
        <span className="inline-flex items-center gap-1.5 text-xs font-medium text-slate-600 whitespace-nowrap">
          <HelpCircle className="w-3.5 h-3.5 text-slate-500 shrink-0" aria-hidden="true" />
          <span>
            {label ??
              (state === 'running'
                ? 'Running'
                : state === 'pending-approval'
                  ? 'Awaiting Approval'
                  : 'Unknown')}
          </span>
        </span>
      );
  }
}
