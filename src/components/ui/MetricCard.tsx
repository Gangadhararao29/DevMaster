import type {ReactNode} from 'react';

interface MetricCardProps {
  readonly label: string;
  readonly value: ReactNode;
  readonly detail?: ReactNode;
  readonly icon?: ReactNode;
  readonly status?: ReactNode;
}

export function MetricCard({label, value, detail, icon, status}: MetricCardProps) {
  return (
    <div className="bg-white border border-slate-200/90 rounded-lg px-4 py-3.5 shadow-[0_1px_2px_rgba(15,23,42,0.03)] flex flex-col justify-between gap-2">
      <div className="flex items-center justify-between gap-2">
        <span className="text-xs font-medium text-slate-500">{label}</span>
        {icon && <span className="text-slate-400 shrink-0">{icon}</span>}
      </div>
      <div className="flex items-baseline justify-between gap-2 min-w-0">
        <div className="text-xl font-semibold text-slate-900 font-mono tabular-nums tracking-tight truncate">
          {value}
        </div>
        {status && <div className="shrink-0">{status}</div>}
      </div>
      {detail && (
        <div className="text-xs text-slate-500 truncate">{detail}</div>
      )}
    </div>
  );
}
