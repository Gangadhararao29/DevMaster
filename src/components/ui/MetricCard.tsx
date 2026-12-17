import type {ReactNode} from 'react';

interface MetricCardProps {
  readonly label: string;
  readonly value: ReactNode;
  readonly detail?: ReactNode;
  readonly icon?: ReactNode;
  readonly status?: ReactNode;
  readonly tone?: 'default' | 'warning' | 'danger' | 'success';
  readonly onClick?: () => void;
}

export function MetricCard({
  label,
  value,
  detail,
  icon,
  status,
  tone = 'default',
  onClick,
}: MetricCardProps) {
  const toneBorder =
    tone === 'danger'
      ? 'border-red-200/90 bg-red-50/20'
      : tone === 'warning'
        ? 'border-amber-200/90 bg-amber-50/20'
        : tone === 'success'
          ? 'border-emerald-200/80'
          : 'border-slate-200/90';

  const baseClass = `bg-white border ${toneBorder} rounded-lg px-4 py-3.5 shadow-[0_1px_2px_rgba(15,23,42,0.03)] flex flex-col justify-between gap-2 text-left w-full`;

  const content = (
    <>
      <div className="flex items-center justify-between gap-2 w-full">
        <span className="text-xs font-medium text-slate-500">{label}</span>
        {icon && <span className="text-slate-400 shrink-0">{icon}</span>}
      </div>
      <div className="flex items-baseline justify-between gap-2 min-w-0 w-full">
        <div className="text-xl font-semibold text-slate-900 font-mono tabular-nums tracking-tight truncate">
          {value}
        </div>
        {status && <div className="shrink-0">{status}</div>}
      </div>
      {detail && (
        <div className="text-xs text-slate-500 truncate w-full">{detail}</div>
      )}
    </>
  );

  if (onClick) {
    return (
      <button
        type="button"
        onClick={onClick}
        className={`${baseClass} hover:border-slate-300 hover:bg-slate-50/60 transition-colors`}
      >
        {content}
      </button>
    );
  }

  return <div className={baseClass}>{content}</div>;
}
