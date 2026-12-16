import {Fragment, useMemo, useState} from 'react';
import {
  ChevronDown,
  ChevronRight,
  Download,
  RefreshCw,
  Search,
} from 'lucide-react';
import type {
  DetectionResult,
  EnvironmentHealthReport,
  PathDiagnosticFinding,
  ToolDefinition,
} from '../DevDoctor.Core/index.ts';
import type {VersionFeedSnapshot} from '../DevDoctor.Infrastructure/index.ts';
import {StatusIndicator, type SemanticState} from './StatusIndicator.tsx';

interface InventoryViewProps {
  readonly detections: readonly DetectionResult[];
  readonly catalogue: readonly ToolDefinition[];
  readonly pathFindings: readonly PathDiagnosticFinding[];
  readonly health: EnvironmentHealthReport | null;
  readonly feeds: VersionFeedSnapshot | null;
  readonly loading: boolean;
  readonly error: string | null;
  readonly onRefreshScan: (refreshFeeds: boolean) => void;
  readonly onPrepareToolInSetup: (toolId: string) => void;
}

type FilterMode = 'all' | 'installed' | 'missing' | 'attention';

export function InventoryView({
  detections,
  catalogue,
  pathFindings,
  health,
  feeds,
  loading,
  error,
  onRefreshScan,
  onPrepareToolInSetup,
}: InventoryViewProps) {
  const [search, setSearch] = useState('');
  const [filter, setFilter] = useState<FilterMode>('all');
  const [expandedTools, setExpandedTools] = useState<Record<string, boolean>>({});

  const installedCount = detections.filter((d) => d.status === 'installed').length;
  const missingCount = detections.filter((d) => d.status === 'missing').length;
  const attentionCount = detections.filter(
    (d) =>
      d.status === 'unhealthy' ||
      d.status === 'conflict' ||
      d.status === 'unknown' ||
      d.warnings.length > 0,
  ).length;
  const actionableFindings = pathFindings.filter((f) => f.severity === 'error');
  const warningFindings = pathFindings.filter((f) => f.severity === 'warning');
  const infoFindings = pathFindings.filter((f) => f.severity === 'info');

  const filteredDetections = useMemo(() => {
    const query = search.trim().toLowerCase();
    return detections.filter((d) => {
      if (filter === 'installed' && d.status !== 'installed') return false;
      if (filter === 'missing' && d.status !== 'missing') return false;
      if (
        filter === 'attention' &&
        d.status === 'installed' &&
        d.warnings.length === 0
      ) {
        return false;
      }
      if (!query) return true;
      return (
        d.displayName.toLowerCase().includes(query) ||
        d.toolId.toLowerCase().includes(query) ||
        (d.activePath ?? '').toLowerCase().includes(query) ||
        (d.installSource ?? '').toLowerCase().includes(query)
      );
    });
  }, [detections, filter, search]);

  const toggleExpand = (toolId: string) => {
    setExpandedTools((prev) => ({...prev, [toolId]: !prev[toolId]}));
  };

  return (
    <div className="space-y-6">
      {/* Compact workstation health & inventory summary bar */}
      <div className="bg-white border border-slate-200 rounded-lg p-4 grid grid-cols-1 md:grid-cols-2 xl:grid-cols-4 gap-4 divide-y md:divide-y-0 md:divide-x divide-slate-200">
        <div className="pt-2 md:pt-0">
          <div className="text-xs font-medium text-slate-500">Installed Tools</div>
          <div className="mt-1 flex items-baseline justify-between gap-2">
            <span className="text-xl font-semibold text-slate-900 font-mono tabular-nums">
              {installedCount} / {detections.length || 8}
            </span>
            <span className="text-xs text-slate-500">
              {missingCount} missing · {attentionCount} alerts
            </span>
          </div>
        </div>

        <div className="pt-2 md:pt-0 md:pl-4">
          <div className="text-xs font-medium text-slate-500">Operational Health</div>
          <div className="mt-1 flex items-center justify-between gap-2">
            {health ? (
              <StatusIndicator state={health.overallStatus as SemanticState} />
            ) : (
              <span className="text-xs text-slate-400">Checking...</span>
            )}
            <span className="text-xs text-slate-500 truncate">
              {actionableFindings.length} errors · {warningFindings.length} warnings
            </span>
          </div>
        </div>

        <div className="pt-2 md:pt-0 md:pl-4">
          <div className="flex items-center justify-between gap-2">
            <span className="text-xs font-medium text-slate-500">.NET Release Feed</span>
            {feeds?.dotnet.isStale && (
              <span className="text-xs font-medium text-amber-700">
                {feeds.dotnet.source === 'cache-stale' ? 'Stale Cache' : 'Offline'}
              </span>
            )}
          </div>
          <div className="mt-1 font-mono tabular-nums text-sm text-slate-900">
            Latest {feeds?.dotnet.latestVersion ?? '—'} · LTS {feeds?.dotnet.ltsVersion ?? '—'}
          </div>
        </div>

        <div className="pt-2 md:pt-0 md:pl-4">
          <div className="flex items-center justify-between gap-2">
            <span className="text-xs font-medium text-slate-500">Node.js Release Feed</span>
            {feeds?.nodejs.isStale && (
              <span className="text-xs font-medium text-amber-700">
                {feeds.nodejs.source === 'cache-stale' ? 'Stale Cache' : 'Offline'}
              </span>
            )}
          </div>
          <div className="mt-1 font-mono tabular-nums text-sm text-slate-900">
            Latest {feeds?.nodejs.latestVersion ?? '—'} · LTS {feeds?.nodejs.ltsVersion ?? '—'}
          </div>
        </div>
      </div>

      {error && (
        <div
          role="alert"
          className="bg-white border border-red-200 rounded-lg p-4 text-sm text-red-700"
        >
          {error}
        </div>
      )}

      {/* Operational Health Checks (separated from installation presence) */}
      {health && health.checks.length > 0 && (
        <div className="bg-white border border-slate-200 rounded-lg overflow-hidden">
          <div className="px-4 py-3 border-b border-slate-200 flex items-center justify-between gap-4">
            <div>
              <h2 className="text-sm font-semibold text-slate-900">
                Operational Health Checks
              </h2>
              <p className="text-xs text-slate-500 mt-0.5">{health.summary}</p>
            </div>
            <StatusIndicator state={health.overallStatus as SemanticState} />
          </div>
          <div className="divide-y divide-slate-200">
            {health.checks.map((check) => (
              <div
                key={check.id}
                className="px-4 py-2.5 flex flex-wrap items-center justify-between gap-4 text-sm"
              >
                <div className="min-w-0">
                  <div className="flex items-center gap-3">
                    <StatusIndicator state={check.status as SemanticState} />
                    <span className="font-medium text-slate-900">{check.title}</span>
                    <span className="text-slate-600 text-xs">{check.summary}</span>
                  </div>
                  {check.details && (
                    <div className="mt-1 text-xs font-mono text-slate-500 truncate">
                      {check.details}
                    </div>
                  )}
                </div>
                <span className="text-xs font-mono text-slate-400 uppercase">
                  {check.category}
                </span>
              </div>
            ))}
          </div>
        </div>
      )}

      {/* Inventory Table */}
      <div className="bg-white border border-slate-200 rounded-lg overflow-hidden">
        <div className="px-4 py-3 border-b border-slate-200 flex flex-wrap items-center justify-between gap-4">
          <div className="flex items-center gap-3 flex-1 min-w-[220px]">
            <div className="relative flex-1 max-w-xs">
              <Search
                className="w-4 h-4 text-slate-400 absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none"
                aria-hidden="true"
              />
              <input
                type="text"
                value={search}
                onChange={(e) => setSearch(e.target.value)}
                placeholder="Filter tools, paths, or sources..."
                aria-label="Filter tools or paths"
                className="w-full pl-9 pr-3 py-1.5 text-sm border border-slate-200 rounded-md focus:outline-none focus:border-emerald-600"
              />
            </div>

            <div className="flex items-center gap-1 p-1 bg-slate-100 rounded-md" role="group" aria-label="Filter tools by status">
              {(
                [
                  ['all', 'All'],
                  ['installed', 'Installed'],
                  ['missing', 'Missing'],
                  ['attention', 'Attention'],
                ] as const
              ).map(([key, label]) => (
                <button
                  key={key}
                  type="button"
                  onClick={() => setFilter(key)}
                  aria-pressed={filter === key}
                  className={`px-2.5 py-1 text-xs font-medium rounded transition-colors whitespace-nowrap ${
                    filter === key
                      ? 'bg-white text-slate-900 shadow-xs'
                      : 'text-slate-600 hover:text-slate-900'
                  }`}
                >
                  {label}
                </button>
              ))}
            </div>
          </div>

          <button
            type="button"
            onClick={() => onRefreshScan(true)}
            disabled={loading}
            className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded-md hover:bg-slate-50 disabled:opacity-50 whitespace-nowrap"
          >
            <RefreshCw className={`w-3.5 h-3.5 ${loading ? 'animate-spin' : ''}`} aria-hidden="true" />
            <span>Refresh Feeds</span>
          </button>
        </div>

        <div className="overflow-x-auto">
          <table className="w-full text-left border-collapse">
            <thead>
              <tr className="bg-slate-50 border-b border-slate-200 text-xs font-medium text-slate-500">
                <th className="py-2.5 px-4">Tool</th>
                <th className="py-2.5 px-4">Status</th>
                <th className="py-2.5 px-4">Active Version</th>
                <th className="py-2.5 px-4">Source / Arch</th>
                <th className="py-2.5 px-4">Active Path</th>
                <th className="py-2.5 px-4 text-right">Action</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-200 text-sm">
              {loading && detections.length === 0 ? (
                <tr>
                  <td colSpan={6} className="py-8 px-4 text-center text-sm text-slate-500">
                    Scanning installed SDKs, runtimes, and PATH entries...
                  </td>
                </tr>
              ) : filteredDetections.length === 0 ? (
                <tr>
                  <td colSpan={6} className="py-8 px-4 text-center text-sm text-slate-500">
                    No tools match the current filter.
                  </td>
                </tr>
              ) : (
                filteredDetections.map((det) => {
                  const isExpanded = Boolean(expandedTools[det.toolId]);
                  const def = catalogue.find((c) => c.id === det.toolId);
                  const canExpand =
                    det.versions.length > 0 ||
                    det.warnings.length > 0 ||
                    (det.installPaths?.length ?? 0) > 0;
                  const needsRemediation =
                    det.status === 'missing' ||
                    det.status === 'unhealthy' ||
                    det.status === 'conflict';

                  return (
                    <Fragment key={det.toolId}>
                      <tr className="hover:bg-slate-50/75 transition-colors h-11">
                        <td className="py-2.5 px-4 font-medium text-slate-900">
                          <div className="flex items-center gap-2">
                            {canExpand ? (
                              <button
                                type="button"
                                onClick={() => toggleExpand(det.toolId)}
                                aria-expanded={isExpanded}
                                aria-label={`Toggle details for ${det.displayName}`}
                                className="p-0.5 text-slate-400 hover:text-slate-700"
                              >
                                {isExpanded ? (
                                  <ChevronDown className="w-4 h-4" />
                                ) : (
                                  <ChevronRight className="w-4 h-4" />
                                )}
                              </button>
                            ) : (
                              <span className="w-5 inline-block" />
                            )}
                            <div>
                              <div>{det.displayName}</div>
                              <div className="text-xs font-normal text-slate-500 font-mono">
                                {det.toolId} · {def?.wingetPackageId ?? det.detectionMethod}
                              </div>
                            </div>
                          </div>
                        </td>
                        <td className="py-2.5 px-4">
                          <StatusIndicator state={det.status as SemanticState} />
                        </td>
                        <td className="py-2.5 px-4 font-mono tabular-nums text-xs text-slate-800">
                          {det.activeVersion ??
                            (det.versions[0]?.version
                              ? `${det.versions[0].version} (off-PATH)`
                              : '—')}
                        </td>
                        <td className="py-2.5 px-4 text-xs text-slate-600 font-mono">
                          {[det.versionManager ?? det.installSource, det.architecture]
                            .filter(Boolean)
                            .join(' · ') || '—'}
                        </td>
                        <td
                          className="py-2.5 px-4 font-mono text-xs text-slate-600 max-w-xs truncate"
                          title={det.activePath ?? undefined}
                        >
                          {det.activePath ?? '—'}
                        </td>
                        <td className="py-2.5 px-4 text-right">
                          {needsRemediation ? (
                            <button
                              type="button"
                              onClick={() => onPrepareToolInSetup(det.toolId)}
                              className="inline-flex items-center gap-1 px-2.5 py-1 text-xs font-medium text-emerald-700 border border-emerald-200 bg-emerald-50/50 rounded hover:bg-emerald-100/60 whitespace-nowrap"
                            >
                              <Download className="w-3 h-3" aria-hidden="true" />
                              <span>
                                {det.status === 'unhealthy'
                                  ? 'Repair in Setup'
                                  : 'Open in Setup'}
                              </span>
                            </button>
                          ) : det.status === 'unknown' ? (
                            <span className="text-xs text-slate-500">Investigate</span>
                          ) : (
                            <span className="text-xs text-slate-400">Ready</span>
                          )}
                        </td>
                      </tr>

                      {isExpanded && canExpand && (
                        <tr className="bg-slate-50/70">
                          <td colSpan={6} className="px-11 py-3 space-y-2 text-xs">
                            {det.versions.length > 0 && (
                              <div className="space-y-1">
                                <div className="font-medium text-slate-700">
                                  Detected Installations ({det.versions.length})
                                </div>
                                <div className="space-y-1 font-mono tabular-nums">
                                  {det.versions.map((v, idx) => (
                                    <div
                                      key={`${v.path}-${idx}`}
                                      className="flex flex-wrap items-center gap-2 text-slate-700"
                                    >
                                      <span className="font-medium text-slate-900">
                                        {v.runtimeName ? `${v.runtimeName} ` : ''}
                                        {v.version}
                                      </span>
                                      <span aria-hidden="true">·</span>
                                      <span className="text-slate-500">{v.kind}</span>
                                      {v.versionManager && (
                                        <>
                                          <span aria-hidden="true">·</span>
                                          <span className="text-slate-600">{v.versionManager}</span>
                                        </>
                                      )}
                                      {v.isActive && (
                                        <>
                                          <span aria-hidden="true">·</span>
                                          <span className="text-emerald-700 font-medium">active</span>
                                        </>
                                      )}
                                      <span aria-hidden="true">·</span>
                                      <span className="text-slate-600">{v.path}</span>
                                    </div>
                                  ))}
                                </div>
                              </div>
                            )}
                            {det.pathResolution && det.pathResolution.shadowedPaths.length > 0 && (
                              <div className="text-amber-800">
                                Shadowed PATH binaries:{' '}
                                <span className="font-mono">
                                  {det.pathResolution.shadowedPaths.join(', ')}
                                </span>
                              </div>
                            )}
                            {det.warnings.length > 0 && (
                              <div className="space-y-1 pt-1">
                                <div className="font-medium text-amber-700">Diagnostics</div>
                                {det.warnings.map((w, idx) => (
                                  <div key={idx} className="text-amber-800">
                                    {w}
                                  </div>
                                ))}
                              </div>
                            )}
                          </td>
                        </tr>
                      )}
                    </Fragment>
                  );
                })
              )}
            </tbody>
          </table>
        </div>
      </div>

      {/* PATH Diagnostics separated into Actionable Failures vs Informational Warnings */}
      {pathFindings.length > 0 && (
        <div className="bg-white border border-slate-200 rounded-lg overflow-hidden">
          <div className="px-4 py-3 border-b border-slate-200 flex items-center justify-between">
            <h2 className="text-sm font-semibold text-slate-900">
              PATH & Environment Findings
            </h2>
            <span className="text-xs text-slate-500 font-mono tabular-nums">
              {actionableFindings.length + warningFindings.length} actionable ·{' '}
              {infoFindings.length} informational
            </span>
          </div>
          <div className="divide-y divide-slate-200">
            {pathFindings.map((finding, idx) => (
              <div
                key={`${finding.code}-${finding.toolId}-${idx}`}
                className="px-4 py-2.5 flex flex-wrap items-center justify-between gap-4 text-sm"
              >
                <div className="flex items-center gap-3">
                  <StatusIndicator
                    state={
                      finding.severity === 'error'
                        ? 'missing'
                        : finding.severity === 'warning'
                          ? 'warning'
                          : 'installed'
                    }
                    label={
                      finding.severity === 'error'
                        ? `Failure: ${finding.code}`
                        : finding.severity === 'warning'
                          ? `Warning: ${finding.code}`
                          : `Info: ${finding.code}`
                    }
                  />
                  <span className="text-slate-800">{finding.message}</span>
                </div>
                <span className="text-xs font-mono text-slate-500">{finding.toolId}</span>
              </div>
            ))}
          </div>
        </div>
      )}
    </div>
  );
}
