import type {ReactNode} from 'react';

interface EmptyStateProps {
  readonly icon: ReactNode;
  readonly title: string;
  readonly description: string;
  readonly action?: ReactNode;
}

export function EmptyState({icon, title, description, action}: EmptyStateProps) {
  return (
    <div className="bg-white border border-slate-200/90 rounded-lg px-6 py-10 text-center shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
      <div className="w-10 h-10 rounded-lg bg-slate-100 border border-slate-200/80 text-slate-500 flex items-center justify-center mx-auto mb-3">
        {icon}
      </div>
      <h3 className="text-sm font-semibold text-slate-900">{title}</h3>
      <p className="text-xs text-slate-500 max-w-md mx-auto mt-1 leading-relaxed">
        {description}
      </p>
      {action && <div className="mt-4 flex justify-center">{action}</div>}
    </div>
  );
}
