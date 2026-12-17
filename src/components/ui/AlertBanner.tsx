import type {ReactNode} from 'react';
import {AlertCircle, AlertTriangle, CheckCircle2, Info} from 'lucide-react';

type AlertTone = 'error' | 'warning' | 'info' | 'success';

interface AlertBannerProps {
  readonly tone: AlertTone;
  readonly title?: string;
  readonly children: ReactNode;
  readonly action?: ReactNode;
}

export function AlertBanner({tone, title, children, action}: AlertBannerProps) {
  const styles: Record<AlertTone, {wrapper: string; iconColor: string; titleColor: string}> = {
    error: {
      wrapper: 'bg-red-50/70 border-red-200 text-red-900',
      iconColor: 'text-red-600',
      titleColor: 'text-red-950',
    },
    warning: {
      wrapper: 'bg-amber-50/70 border-amber-200 text-amber-900',
      iconColor: 'text-amber-600',
      titleColor: 'text-amber-950',
    },
    info: {
      wrapper: 'bg-sky-50/70 border-sky-200 text-sky-900',
      iconColor: 'text-sky-600',
      titleColor: 'text-sky-950',
    },
    success: {
      wrapper: 'bg-emerald-50/70 border-emerald-200 text-emerald-900',
      iconColor: 'text-emerald-600',
      titleColor: 'text-emerald-950',
    },
  };

  const Icon =
    tone === 'error'
      ? AlertCircle
      : tone === 'warning'
        ? AlertTriangle
        : tone === 'success'
          ? CheckCircle2
          : Info;

  const toneStyle = styles[tone];

  return (
    <div
      role={tone === 'error' ? 'alert' : 'status'}
      className={`border rounded-lg px-4 py-3 flex flex-wrap items-start justify-between gap-3 text-xs ${toneStyle.wrapper}`}
    >
      <div className="flex items-start gap-2.5 min-w-0 flex-1">
        <Icon className={`w-4 h-4 shrink-0 mt-0.5 ${toneStyle.iconColor}`} aria-hidden="true" />
        <div className="min-w-0 space-y-0.5">
          {title && <div className={`font-semibold ${toneStyle.titleColor}`}>{title}</div>}
          <div className="leading-relaxed">{children}</div>
        </div>
      </div>
      {action && <div className="shrink-0">{action}</div>}
    </div>
  );
}
