import {Fragment, useMemo, useState} from 'react';
import {
  Activity,
  AlertTriangle,
  CheckCircle2,
  ChevronDown,
  ChevronRight,
  Download,
  RefreshCw,
  Search,
  Server,
  Terminal,
  X,
} from 'lucide-react';
import type {
  DetectionResult,
  EnvironmentHealthReport,
  PathDiagnosticFinding,
  ToolDefinition,
} from '../DevDoctor.Core/index.ts';
import type {VersionFeedSnapshot} from '../DevDoctor.Infrastructure/index.ts';
import {StatusIndicator, type SemanticState} from './StatusIndicator.tsx';
import {AlertBanner} from './ui/AlertBanner.tsx';
import {EmptyState} from './ui/EmptyState.tsx';
import {MetricGridSkeleton, TableSkeleton} from './ui/LoadingSkeleton.tsx';
import {MetricCard} from './ui/MetricCard.tsx';
import {SectionHeader} from './ui/SectionHeader.tsx';
import {ToolIcon} from './ui/ToolIcon.tsx';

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
type SortMode = 'group' | 'attention' | 'name' | 'status';

const TECH_GROUP_ORDER = [
  'JavaScript & Node.js',
  '.NET Platform',
  'Developer Tools & Containers',
] as const;

type TechGroup = (typeof TECH_GROUP_ORDER)[number];

function resolveTechGroup(toolId: string, def?: ToolDefinition): TechGroup {
  if (
    toolId === 'nodejs' ||
    toolId === 'npm' ||
    toolId === 'angular-cli' ||
    def?.detectorKind === 'nodejs' ||
    def?.installStrategy === 'npm-global'
  ) {
    return 'JavaScript & Node.js';
  }
  if (toolId === 'dotnet' || def?.detectorKind === 'dotnet') {
    return '.NET Platform';
  }
  return 'Developer Tools & Containers';
}

function statusSortRank(det: DetectionResult): number {
  if (det.status === 'missing') return 0;
  if (det.status === 'unhealthy') return 1;
  if (det.status === 'conflict') return 2;
  if (det.status === 'unknown') return 3;
  if (det.warnings.length > 0) return 4;
  return 5;
}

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
  const [sortBy, setSortBy] = useState<SortMode>('group');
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
    const matched = detections.filter((d) => {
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
        (d.installSource ?? '').toLowerCase().includes(query) ||
        (d.activeVersion ?? '').toLowerCase().includes(query)
      );
    });

    if (sortBy === 'attention') {
      return [...matched].sort(
        (a, b) =>
          statusSortRank(a) - statusSortRank(b) ||
          a.displayName.localeCompare(b.displayName),
      );
    }
    if (sortBy === 'name') {
      return [...matched].sort((a, b) => a.displayName.localeCompare(b.displayName));
    }
    if (sortBy === 'status') {
      return [...matched].sort(
        (a, b) =>
          a.status.localeCompare(b.status) ||
          a.displayName.localeCompare(b.displayName),
      );
    }
    return matched;
  }, [detections, filter, search, sortBy]);

  const groupedDetections = useMemo(() => {
    const groups = new Map<TechGroup, DetectionResult[]>();
    for (const group of TECH_GROUP_ORDER) {
      groups.set(group, []);
    }
    for (const det of filteredDetections) {
      const def = catalogue.find((c) => c.id === det.toolId);
      const group = resolveTechGroup(det.toolId, def);
      groups.get(group)?.push(det);
    }
    return TECH_GROUP_ORDER.map((group) => ({
      group,
      items: groups.get(group) ?? [],
    })).filter((g) => g.items.length > 0);
  }, [filteredDetections, catalogue]);

  const toggleExpand = (toolId: string) => {
    setExpandedTools((prev) => ({...prev, [toolId]: !prev[toolId]}));
  };

  if (loading && detections.length === 0) {
    return (
      <div className="space-y-5">
        <MetricGridSkeleton count={4} />
        <TableSkeleton
          rows={6}
          columns={6}
          message="Scanning installed SDKs, runtimes, and PATH entries..."
        />
      </div>
    );
  }

  return (
    <div className="space-y-5">
      {error && (
        <AlertBanner tone="error" title="Workstation Scan Error">
          {error}
        </AlertBanner>
      )}

      {/* Workstation Metric Cards */}
      <div className="grid grid-cols-1 sm:grid-cols-2 xl:grid-cols-4 gap-3">
        <MetricCard
          label="Workstation Health"
          value={
            health
              ? health.overallStatus === 'healthy'
                ? 'Healthy'
                : health.overallStatus === 'degraded'
                  ? 'Degraded'
                  : 'Action Needed'
              : 'Checking'
          }
          status={
            health ? (
              <StatusIndicator state={health.overallStatus as SemanticState} />
            ) : undefined
          }
          detail={
            health
              ? `${health.checks.filter((c) => c.status === 'healthy').length}/${health.checks.length} operational checks passing`
              : 'Evaluating runtime integrity'
          }
          icon={<Activity className="w-4 h-4" aria-hidden="true" />}
        />

        <MetricCard
          label="Installed Tools"
          value={`${installedCount} / ${detections.length || catalogue.length || 8}`}
          detail={
            detections.length > 0
              ? `${Math.round((installedCount / detections.length) * 100)}% of tracked catalogue ready`
              : 'No scan data yet'
          }
          icon={<CheckCircle2 className="w-4 h-4 text-emerald-600" aria-hidden="true" />}
        />

        <MetricCard
          label="Missing Tools"
          value={missingCount}
          detail={
            missingCount === 0
              ? 'All tracked tools detected'
              : `${missingCount} tool${missingCount === 1 ? '' : 's'} not found on PATH`
          }
          icon={<Server className="w-4 h-4" aria-hidden="true" />}
        />

        <MetricCard
          label="Attention Required"
          value={attentionCount + actionableFindings.length}
          detail={`${actionableFindings.length} PATH errors · ${warningFindings.length} warnings`}
          icon={
            <AlertTriangle
              className={`w-4 h-4 ${
                attentionCount + actionableFindings.length > 0
                  ? 'text-amber-600'
                  : 'text-slate-400'
              }`}
              aria-hidden="true"
            />
          }
        />
      </div>

      {/* Compact Upstream Release Feeds Strip */}
      <div className="bg-white border border-slate-200/90 rounded-lg px-4 py-3 shadow-[0_1px_2px_rgba(15,23,42,0.03)] flex flex-wrap items-center justify-between gap-4">
        <div className="flex flex-wrap items-center gap-6">
          <div className="flex items-center gap-3">
            <ToolIcon toolId="dotnet" className="w-4 h-4" />
            <div>
              <div className="flex items-center gap-2 text-xs font-medium text-slate-500">
                <span>.NET Release Feed</span>
                {feeds?.dotnet.isStale && (
                  <span className="text-[11px] font-medium text-amber-700">
                    · {feeds.dotnet.source === 'cache-stale' ? 'Stale Cache' : 'Offline'}
                  </span>
                )}
              </div>
              <div className="font-mono tabular-nums text-xs font-medium text-slate-900 mt-0.5">
                Latest {feeds?.dotnet.latestVersion ?? '—'} · LTS{' '}
                {feeds?.dotnet.ltsVersion ?? '—'}
              </div>
            </div>
          </div>

          <div className="hidden sm:block h-7 w-px bg-slate-200" aria-hidden="true" />

          <div className="flex items-center gap-3">
            <ToolIcon toolId="nodejs" className="w-4 h-4" />
            <div>
              <div className="flex items-center gap-2 text-xs font-medium text-slate-500">
                <span>Node.js Release Feed</span>
                {feeds?.nodejs.isStale && (
                  <span className="text-[11px] font-medium text-amber-700">
                    · {feeds.nodejs.source === 'cache-stale' ? 'Stale Cache' : 'Offline'}
                  </span>
                )}
              </div>
              <div className="font-mono tabular-nums text-xs font-medium text-slate-900 mt-0.5">
                Latest {feeds?.nodejs.latestVersion ?? '—'} · LTS{' '}
                {feeds?.nodejs.ltsVersion ?? '—'}
              </div>
            </div>
          </div>
        </div>

        <button
          type="button"
          onClick={() => onRefreshScan(true)}
          disabled={loading}
          className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded-md hover:bg-slate-50 disabled:opacity-50 transition-colors whitespace-nowrap"
        >
          <RefreshCw className={`w-3.5 h-3.5 ${loading ? 'animate-spin' : ''}`} aria-hidden="true" />
          <span>Refresh Feeds</span>
        </button>
      </div>

      {/* Operational Health Checks (Visually distinct section) */}
      {health && health.checks.length > 0 && (
        <section className="bg-white border border-slate-200/90 rounded-lg overflow-hidden shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
          <SectionHeader
            title="Operational Health Checks"
            subtitle={health.summary}
            actions={<StatusIndicator state={health.overallStatus as SemanticState} />}
          />
          <div className="grid grid-cols-1 md:grid-cols-2 divide-y md:divide-y-0 md:gap-px bg-slate-200/70">
            {health.checks.map((check) => (
              <div
                key={check.id}
                className="bg-white px-4 py-3 flex items-start justify-between gap-3"
              >
                <div className="min-w-0 space-y-1">
                  <div className="flex flex-wrap items-center gap-2">
                    <StatusIndicator state={check.status as SemanticState} />
                    <span className="text-xs font-semibold text-slate-900">
                      {check.title}
                    </span>
                  </div>
                  <p className="text-xs text-slate-600">{check.summary}</p>
                  {check.details && (
                    <div
                      className="text-[11px] font-mono text-slate-500 truncate"
                      title={check.details}
                    >
                      {check.details}
                    </div>
                  )}
                </div>
                <span className="text-[10px] font-mono font-medium text-slate-400 uppercase tracking-wider shrink-0 mt-0.5">
                  {check.category}
                </span>
              </div>
            ))}
          </div>
        </section>
      )}

      {/* Tool Inventory Section */}
      <section className="bg-white border border-slate-200/90 rounded-lg overflow-hidden shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
        <div className="px-4 py-3 border-b border-slate-200/80 flex flex-wrap items-center justify-between gap-3">
          <div>
            <h2 className="text-sm font-semibold text-slate-900">Tool Inventory</h2>
            <p className="text-xs text-slate-500 mt-0.5">
              Expand any tool to inspect multi-version installs, PATH priority, and diagnostics
            </p>
          </div>

          <div className="flex flex-wrap items-center gap-2.5">
            <div className="relative min-w-[210px]">
              <Search
                className="w-3.5 h-3.5 text-slate-400 absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none"
                aria-hidden="true"
              />
              <input
                type="text"
                value={search}
                onChange={(e) => setSearch(e.target.value)}
                placeholder="Search tools, versions, paths..."
                aria-label="Filter tools or paths"
                className="w-full pl-8 pr-7 py-1.5 text-xs border border-slate-200 rounded-md bg-slate-50/50 focus:bg-white focus:outline-none focus:border-emerald-600 transition-colors"
              />
              {search && (
                <button
                  type="button"
                  onClick={() => setSearch('')}
                  aria-label="Clear search"
                  className="absolute right-2 top-1/2 -translate-y-1/2 text-slate-400 hover:text-slate-700 p-0.5 rounded"
                >
                  <X className="w-3 h-3" aria-hidden="true" />
                </button>
              )}
            </div>

            <select
              value={sortBy}
              onChange={(e) => setSortBy(e.target.value as SortMode)}
              aria-label="Sort tool inventory"
              className="px-2.5 py-1.5 text-xs border border-slate-200 rounded-md bg-white text-slate-700 focus:outline-none focus:border-emerald-600"
            >
              <option value="group">Group by Technology</option>
              <option value="attention">Sort: Needs Attention</option>
              <option value="name">Sort: Name (A–Z)</option>
              <option value="status">Sort: Status</option>
            </select>

            <div
              className="flex items-center gap-0.5 p-0.5 bg-slate-100 rounded-md border border-slate-200/60"
              role="group"
              aria-label="Filter tools by status"
            >
              {(
                [
                  ['all', `All (${detections.length})`],
                  ['installed', `Installed (${installedCount})`],
                  ['missing', `Missing (${missingCount})`],
                  ['attention', `Attention (${attentionCount})`],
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
        </div>

        {filteredDetections.length === 0 ? (
          <div className="p-6">
            <EmptyState
              icon={<Terminal className="w-5 h-5" aria-hidden="true" />}
              title="No matching tools"
              description="No scanned tools matched your search query or selected status filter."
              action={
                (search || filter !== 'all') && (
                  <button
                    type="button"
                    onClick={() => {
                      setSearch('');
                      setFilter('all');
                    }}
                    className="px-3 py-1.5 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded-md hover:bg-slate-50"
                  >
                    Clear Filters
                  </button>
                )
              }
            />
          </div>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full text-left border-collapse">
              <thead>
                <tr className="bg-slate-50/80 border-b border-slate-200/80 text-[11px] font-semibold uppercase tracking-wider text-slate-500">
                  <th scope="col" className="py-2.5 px-4">Tool</th>
                  <th scope="col" className="py-2.5 px-4 whitespace-nowrap">Status</th>
                  <th scope="col" className="py-2.5 px-4 whitespace-nowrap">Active Version</th>
                  <th scope="col" className="py-2.5 px-4 whitespace-nowrap">Source / Arch</th>
                  <th scope="col" className="py-2.5 px-4">Active Path</th>
                  <th scope="col" className="py-2.5 px-4 text-right whitespace-nowrap">Action</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-200/70 text-sm">
                {(sortBy === 'group'
                  ? groupedDetections
                  : [{group: null, items: filteredDetections}]
                ).map(({group, items}) => (
                  <Fragment key={group ?? 'flat'}>
                    {group && (
                      <tr className="bg-slate-50/90 border-t border-slate-200/80 first:border-t-0">
                        <td colSpan={6} className="py-1.5 px-4">
                          <div className="flex items-center justify-between text-[11px] font-semibold uppercase tracking-wider text-slate-500">
                            <span>{group}</span>
                            <span className="font-mono tabular-nums font-medium">
                              {items.filter((i) => i.status === 'installed').length}/{items.length}{' '}
                              installed
                            </span>
                          </div>
                        </td>
                      </tr>
                    )}

                    {items.map((det) => {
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
                      const extraVersions = Math.max(0, det.versions.length - 1);
                      const subtitle =
                        def?.installStrategy === 'npm-global'
                          ? 'npm global package'
                          : def?.wingetPackageId ?? det.detectionMethod;

                      return (
                        <Fragment key={det.toolId}>
                          <tr className="hover:bg-slate-50/80 transition-colors">
                            <td className="py-2.5 px-4">
                              <div className="flex items-center gap-2.5">
                                {canExpand ? (
                                  <button
                                    type="button"
                                    onClick={() => toggleExpand(det.toolId)}
                                    aria-expanded={isExpanded}
                                    aria-label={`Toggle details for ${det.displayName}`}
                                    className="p-1 -ml-1 text-slate-400 hover:text-slate-700 rounded transition-colors"
                                  >
                                    {isExpanded ? (
                                      <ChevronDown className="w-4 h-4" aria-hidden="true" />
                                    ) : (
                                      <ChevronRight className="w-4 h-4" aria-hidden="true" />
                                    )}
                                  </button>
                                ) : (
                                  <span className="w-5 inline-block shrink-0" />
                                )}
                                <ToolIcon toolId={det.toolId} />
                                <div className="min-w-0">
                                  <div className="text-xs font-semibold text-slate-900">
                                    {det.displayName}
                                  </div>
                                  <div className="text-[11px] text-slate-500 font-mono truncate">
                                    {subtitle}
                                  </div>
                                </div>
                              </div>
                            </td>
                            <td className="py-2.5 px-4 whitespace-nowrap">
                              <StatusIndicator state={det.status as SemanticState} />
                            </td>
                            <td className="py-2.5 px-4 font-mono tabular-nums text-xs text-slate-800 whitespace-nowrap">
                              <span>
                                {det.activeVersion ??
                                  (det.versions[0]?.version
                                    ? `${det.versions[0].version} (off-PATH)`
                                    : '—')}
                              </span>
                              {extraVersions > 0 && (
                                <button
                                  type="button"
                                  onClick={() => toggleExpand(det.toolId)}
                                  className="ml-2 text-[11px] font-sans font-medium text-emerald-700 hover:underline"
                                >
                                  +{extraVersions} more
                                </button>
                              )}
                            </td>
                            <td className="py-2.5 px-4 text-xs text-slate-600 font-mono whitespace-nowrap">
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
                            <td className="py-2.5 px-4 text-right whitespace-nowrap">
                              {needsRemediation ? (
                                <button
                                  type="button"
                                  onClick={() => onPrepareToolInSetup(det.toolId)}
                                  className="inline-flex items-center gap-1.5 px-2.5 py-1 text-xs font-medium text-emerald-700 border border-emerald-200 bg-emerald-50/60 rounded hover:bg-emerald-100/70 transition-colors whitespace-nowrap"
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
                              <td
                                colSpan={6}
                                className="px-12 py-3.5 space-y-3 text-xs border-t border-slate-200/60"
                              >
                                {det.versions.length > 0 && (
                                  <div className="space-y-1.5">
                                    <div className="font-semibold text-slate-700">
                                      Detected Installations ({det.versions.length})
                                    </div>
                                    <div className="divide-y divide-slate-200/70 font-mono tabular-nums">
                                      {det.versions.map((v, idx) => (
                                        <div
                                          key={`${v.path}-${idx}`}
                                          className="flex flex-wrap items-center gap-x-3 gap-y-1 py-1.5 text-slate-700"
                                        >
                                          <span className="font-semibold text-slate-900 min-w-[90px]">
                                            {v.runtimeName ? `${v.runtimeName} ` : ''}
                                            {v.version}
                                          </span>
                                          <span className="text-slate-500">{v.kind}</span>
                                          {v.versionManager && (
                                            <span className="text-slate-600">
                                              {v.versionManager}
                                            </span>
                                          )}
                                          {v.isActive && (
                                            <span className="text-emerald-700 font-semibold font-sans">
                                              Active on PATH
                                            </span>
                                          )}
                                          <span className="text-slate-600 break-all">
                                            {v.path}
                                          </span>
                                        </div>
                                      ))}
                                    </div>
                                  </div>
                                )}

                                {det.pathResolution &&
                                  det.pathResolution.shadowedPaths.length > 0 && (
                                    <div className="text-amber-900 bg-amber-50/80 rounded px-3 py-2">
                                      <span className="font-semibold">
                                        Shadowed PATH binaries ({det.pathResolution.shadowedPaths.length}):
                                      </span>{' '}
                                      <span className="font-mono break-all">
                                        {det.pathResolution.shadowedPaths.join(', ')}
                                      </span>
                                    </div>
                                  )}

                                {det.warnings.length > 0 && (
                                  <div className="space-y-1">
                                    <div className="font-semibold text-amber-800">Diagnostics</div>
                                    {det.warnings.map((w, idx) => (
                                      <div
                                        key={idx}
                                        className="text-amber-900 bg-amber-50/70 rounded px-2.5 py-1.5"
                                      >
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
                    })}
                  </Fragment>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      {/* PATH & Environment Findings */}
      {pathFindings.length > 0 && (
        <section className="bg-white border border-slate-200/90 rounded-lg overflow-hidden shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
          <SectionHeader
            title="PATH & Environment Findings"
            subtitle="Precedence conflicts, broken shims, and directory hygiene notices"
            actions={
              <span className="text-xs text-slate-500 font-mono tabular-nums">
                {actionableFindings.length + warningFindings.length} actionable ·{' '}
                {infoFindings.length} informational
              </span>
            }
          />
          <div className="divide-y divide-slate-200/70">
            {pathFindings.map((finding, idx) => (
              <div
                key={`${finding.code}-${finding.toolId}-${idx}`}
                className="px-4 py-2.5 flex flex-wrap items-center justify-between gap-4 text-xs hover:bg-slate-50/60 transition-colors"
              >
                <div className="flex flex-wrap items-center gap-3 min-w-0">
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
                <span className="font-mono text-slate-500 shrink-0">{finding.toolId}</span>
              </div>
            ))}
          </div>
        </section>
      )}
    </div>
  );
}
