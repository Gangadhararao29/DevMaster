interface TableSkeletonProps {
  readonly rows?: number;
  readonly columns?: number;
  readonly message?: string;
}

export function TableSkeleton({
  rows = 5,
  columns = 5,
  message,
}: TableSkeletonProps) {
  return (
    <div className="bg-white border border-slate-200/90 rounded-lg overflow-hidden shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
      {message && (
        <div className="px-4 py-3 border-b border-slate-200/80 text-xs text-slate-500">
          {message}
        </div>
      )}
      <div className="divide-y divide-slate-200/70">
        {Array.from({length: rows}).map((_, rIdx) => (
          <div
            key={rIdx}
            className="px-4 py-3 flex items-center gap-4"
            aria-hidden="true"
          >
            {Array.from({length: columns}).map((__, cIdx) => (
              <div
                key={cIdx}
                className={`h-3.5 rounded bg-slate-100 ${
                  cIdx === 0 ? 'w-36' : cIdx === columns - 1 ? 'w-20 ml-auto' : 'flex-1 max-w-[140px]'
                }`}
              />
            ))}
          </div>
        ))}
      </div>
    </div>
  );
}

export function MetricGridSkeleton({count = 4}: {readonly count?: number}) {
  return (
    <div
      className="grid grid-cols-1 sm:grid-cols-2 xl:grid-cols-4 gap-3"
      aria-hidden="true"
    >
      {Array.from({length: count}).map((_, idx) => (
        <div
          key={idx}
          className="bg-white border border-slate-200/90 rounded-lg px-4 py-3.5 space-y-2.5"
        >
          <div className="h-3 w-24 rounded bg-slate-100" />
          <div className="h-6 w-16 rounded bg-slate-100" />
          <div className="h-3 w-32 rounded bg-slate-100" />
        </div>
      ))}
    </div>
  );
}
