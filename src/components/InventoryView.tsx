import {Fragment, useMemo, useState} from 'react';
import {
  ChevronDown,
  ChevronRight,
  Download,
  RefreshCw,
  Search,
  ShieldCheck,
} from 'lucide-react';
import type {
  DetectionResult,
  PathDiagnosticFinding,
  PlanAction,
  RemediationPlan,
  ToolDefinition,
} from '../DevDoctor.Core/index.ts';
import type {
  ExecutionStreamEvent,
  VersionFeedSnapshot,
} from '../DevDoctor.Infrastructure/index.ts';
import {StatusIndicator, type SemanticState} from './StatusIndicator.tsx';

interface InventoryViewProps {
  readonly detections: readonly DetectionResult[];
  readonly catalogue: readonly ToolDefinition[];
  readonly pathFindings: readonly PathDiagnosticFinding[];
  readonly feeds: VersionFeedSnapshot | null;
  readonly loading: boolean;
  readonly error: string | null;
  readonly onRefreshScan: (refreshFeeds: boolean) => void;
  readonly onRequestToolPlan: (toolId: string) => Promise<RemediationPlan>;
  readonly onExecutePlanAction: (
    planId: string,
    actionId: string,
    onEvent: (event: ExecutionStreamEvent) => void,
  ) => Promise<void>;
}

type FilterMode = 'all' | 'installed' | 'missing' | 'attention';

export function InventoryView({
  detections,
  catalogue,
  pathFindings,
  feeds,
  loading,
  error,
  onRefreshScan,
  onRequestToolPlan,
  onExecutePlanAction,
}: InventoryViewProps) {
  const [search, setSearch] = useState('');
  const [filter, setFilter] = useState<FilterMode>('all');
  const [expandedTools, setExpandedTools] = useState<Record<string, boolean>>({});
  const [pendingPlan, setPendingPlan] = useState<RemediationPlan | null>(null);
  const [executingActionId, setExecutingActionId] = useState<string | null>(null);
  const [actionLogs, setActionLogs] = useState<string[]>([]);
  const [actionStatus, setActionStatus] = useState<PlanAction['status'] | null>(null);
  const [planError, setPlanError] = useState<string | null>(null);

  const installedCount = detections.filter((d) => d.status === 'installed').length;
  const missingCount = detections.filter((d) => d.status === 'missing').length;
  const warningCount = pathFindings.filter((f) => f.severity !== 'info').length;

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
        (d.activePath ?? '').toLowerCase().includes(query)
      );
    });
  }, [detections, filter, search]);

  const toggleExpand = (toolId: string) => {
    setExpandedTools((prev) => ({...prev, [toolId]: !prev[toolId]}));
  };

  const handlePrepareInstall = async (toolId: string) => {
    setPlanError(null);
    setActionLogs([]);
    setActionStatus(null);
    try {
      const plan = await onRequestToolPlan(toolId);
      setPendingPlan(plan);
    } catch (err) {
      setPlanError(err instanceof Error ? err.message : 'Failed to create plan.');
    }
  };

  const handleApproveAndRun = async (plan: RemediationPlan, action: PlanAction) => {
    setExecutingActionId(action.actionId);
    setActionLogs([]);
    setActionStatus('running');
    setPlanError(null);

    try {
      await onExecutePlanAction(plan.planId, action.actionId, (event) => {
        if (event.message) {
          setActionLogs((prev) => [...prev, event.message]);
        }
        if (event.status) {
          setActionStatus(event.status);
        }
      });
      onRefreshScan(false);
    } catch (err) {
      setActionStatus('failed');
      setPlanError(err instanceof Error ? err.message : 'Execution failed.');
    } finally {
      setExecutingActionId(null);
    }
  };

  return (
    <div className="space-y-6">
      {/* Summary KPI strip */}
      <div className="grid grid-cols-1 md:grid-cols-2 xl:grid-cols-4 gap-4">
        <div className="bg-white border border-slate-200 rounded-lg p-4">
          <div className="text-xs font-medium text-slate-500">Installed Tools</div>
          <div className="mt-1.5 flex items-baseline justify-between">
            <span className="text-2xl font-semibold text-slate-900 font-mono tabular-nums">
              {installedCount} / {detections.length || 8}
            </span>
            <span className="text-xs text-slate-500">Core catalogue</span>
          </div>
        </div>

        <div className="bg-white border border-slate-200 rounded-lg p-4">
          <div className="text-xs font-medium text-slate-500">Missing or Attention</div>
          <div className="mt-1.5 flex items-baseline justify-between">
            <span className="text-2xl font-semibold text-slate-900 font-mono tabular-nums">
              {missingCount} missing · {warningCount} alerts
            </span>
          </div>
        </div>

        <div className="bg-white border border-slate-200 rounded-lg p-4">
          <div className="flex items-center justify-between gap-2">
            <span className="text-xs font-medium text-slate-500">.NET Release Feed</span>
            {feeds?.dotnet.isStale && (
              <span className="text-xs font-medium text-amber-700">
                {feeds.dotnet.source === 'cache-stale' ? 'Stale Cache' : 'Offline'}
              </span>
            )}
          </div>
          <div className="mt-1.5 font-mono tabular-nums text-sm text-slate-900">
            Latest {feeds?.dotnet.latestVersion ?? '—'} · LTS {feeds?.dotnet.ltsVersion ?? '—'}
          </div>
        </div>

        <div className="bg-white border border-slate-200 rounded-lg p-4">
          <div className="flex items-center justify-between gap-2">
            <span className="text-xs font-medium text-slate-500">Node.js Release Feed</span>
            {feeds?.nodejs.isStale && (
              <span className="text-xs font-medium text-amber-700">
                {feeds.nodejs.source === 'cache-stale' ? 'Stale Cache' : 'Offline'}
              </span>
            )}
          </div>
          <div className="mt-1.5 font-mono tabular-nums text-sm text-slate-900">
            Latest {feeds?.nodejs.latestVersion ?? '—'} · LTS {feeds?.nodejs.ltsVersion ?? '—'}
          </div>
        </div>
      </div>

      {error && (
        <div className="bg-white border border-red-200 rounded-lg p-4 text-sm text-red-700">
          {error}
        </div>
      )}

      {/* Pre-approval WinGet execution drawer */}
      {pendingPlan && pendingPlan.actions[0] && (
        <div className="bg-white border border-slate-300 rounded-lg p-5 space-y-4">
          <div className="flex flex-wrap items-start justify-between gap-4">
            <div>
              <h3 className="text-sm font-semibold text-slate-900">
                Review Install Action: {pendingPlan.actions[0].displayName}
              </h3>
              <div className="mt-1 flex flex-wrap items-center gap-2 text-xs text-slate-500">
                <span>Package ID: <strong className="font-mono text-slate-800">{pendingPlan.actions[0].wingetPackageId}</strong></span>
                <span aria-hidden="true">·</span>
                <span>{pendingPlan.actions[0].targetDescription}</span>
              </div>
            </div>
            <div className="flex items-center gap-2 shrink-0">
              <button
                type="button"
                onClick={() => setPendingPlan(null)}
                disabled={executingActionId !== null}
                className="px-3 py-1.5 text-xs font-medium text-slate-700 bg-white border border-slate-300 rounded-md hover:bg-slate-50 disabled:opacity-50 whitespace-nowrap"
              >
                Dismiss
              </button>
              <button
                type="button"
                onClick={() => handleApproveAndRun(pendingPlan, pendingPlan.actions[0])}
                disabled={executingActionId !== null}
                className="inline-flex items-center gap-1.5 px-3.5 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 disabled:opacity-50 whitespace-nowrap"
              >
                <ShieldCheck className="w-3.5 h-3.5" aria-hidden="true" />
                <span>{executingActionId ? 'Installing...' : 'Approve & Install'}</span>
              </button>
            </div>
          </div>

          <div className="bg-slate-50 border border-slate-200 rounded-md px-3 py-2 font-mono text-xs text-slate-800 overflow-x-auto">
            {pendingPlan.actions[0].command.executable}{' '}
            {pendingPlan.actions[0].command.args.join(' ')}
          </div>

          {planError && (
            <div className="text-xs text-red-700">{planError}</div>
          )}

          {(actionLogs.length > 0 || actionStatus) && (
            <div className="space-y-2">
              <div className="flex items-center justify-between text-xs">
                <span className="font-medium text-slate-700">Installer Output & Verification</span>
                {actionStatus && <StatusIndicator state={actionStatus as SemanticState} />}
              </div>
              <pre className="bg-slate-900 text-slate-100 rounded-md p-3 font-mono text-xs max-h-48 overflow-y-auto whitespace-pre-wrap">
                {actionLogs.join('\n') || 'Waiting for installer output...'}
              </pre>
            </div>
          )}
        </div>
      )}

      {/* Inventory table */}
      <div className="bg-white border border-slate-200 rounded-lg overflow-hidden">
        <div className="px-4 py-3 border-b border-slate-200 flex flex-wrap items-center justify-between gap-4">
          <div className="flex items-center gap-3 flex-1 min-w-[220px]">
            <div className="relative flex-1 max-w-xs">
              <Search className="w-4 h-4 text-slate-400 absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none" aria-hidden="true" />
              <input
                type="text"
                value={search}
                onChange={(e) => setSearch(e.target.value)}
                placeholder="Filter tools or paths..."
                aria-label="Filter tools or paths"
                className="w-full pl-9 pr-3 py-1.5 text-sm border border-slate-200 rounded-md focus:outline-none focus:border-emerald-600"
              />
            </div>

            <div className="flex items-center gap-1 p-1 bg-slate-100 rounded-md">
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
                <th className="py-2.5 px-4">Active Path</th>
                <th className="py-2.5 px-4 text-right">Versions</th>
                <th className="py-2.5 px-4 text-right">Action</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-200 text-sm">
              {loading && detections.length === 0 ? (
                Array.from({length: 6}).map((_, idx) => (
                  <tr key={idx} className="h-11">
                    <td colSpan={6} className="px-4 py-2">
                      <div className="h-4 bg-slate-100 rounded w-full animate-pulse" />
                    </td>
                  </tr>
                ))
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
                  const canExpand = det.versions.length > 0 || det.warnings.length > 0;

                  return (
                    <Fragment key={det.toolId}>
                      <tr
                        className="hover:bg-slate-50/75 transition-colors h-11"
                      >
                        <td className="py-2.5 px-4 font-medium text-slate-900">
                          <div className="flex items-center gap-2">
                            {canExpand ? (
                              <button
                                type="button"
                                onClick={() => toggleExpand(det.toolId)}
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
                          {det.activeVersion ?? (det.versions[0]?.version ? `${det.versions[0].version} (off-PATH)` : '—')}
                        </td>
                        <td className="py-2.5 px-4 font-mono text-xs text-slate-600 max-w-xs truncate" title={det.activePath ?? undefined}>
                          {det.activePath ?? '—'}
                        </td>
                        <td className="py-2.5 px-4 text-right font-mono tabular-nums text-xs text-slate-700">
                          {det.versions.length}
                        </td>
                        <td className="py-2.5 px-4 text-right">
                          {det.status !== 'installed' ? (
                            <button
                              type="button"
                              onClick={() => handlePrepareInstall(det.toolId)}
                              className="inline-flex items-center gap-1 px-2.5 py-1 text-xs font-medium text-emerald-700 border border-emerald-200 bg-emerald-50/50 rounded hover:bg-emerald-100/60 whitespace-nowrap"
                            >
                              <Download className="w-3 h-3" aria-hidden="true" />
                              <span>Prepare Install</span>
                            </button>
                          ) : (
                            <span className="text-xs text-slate-400">Ready</span>
                          )}
                        </td>
                      </tr>

                      {isExpanded && canExpand && (
                        <tr key={`${det.toolId}-details`} className="bg-slate-50/70">
                          <td colSpan={6} className="px-11 py-3 space-y-2 text-xs">
                            {det.versions.length > 0 && (
                              <div className="space-y-1">
                                <div className="font-medium text-slate-700">
                                  Detected Installations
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
                            {det.warnings.length > 0 && (
                              <div className="space-y-1 pt-1">
                                <div className="font-medium text-amber-700">Warnings</div>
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

      {/* PATH Diagnostics */}
      {pathFindings.length > 0 && (
        <div className="bg-white border border-slate-200 rounded-lg overflow-hidden">
          <div className="px-4 py-3 border-b border-slate-200 flex items-center justify-between">
            <h2 className="text-sm font-semibold text-slate-900">
              Read-Only PATH Diagnostics
            </h2>
            <span className="text-xs text-slate-500 font-mono tabular-nums">
              {pathFindings.length} findings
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
                    label={finding.code}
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
