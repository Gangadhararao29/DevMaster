import {Fragment, useMemo, useState} from 'react';
import {
  AlertTriangle,
  Check,
  ChevronDown,
  ChevronRight,
  Copy,
  Package,
  Play,
  Search,
  ShieldCheck,
  Terminal,
} from 'lucide-react';
import type {
  DependencyAnalysisReport,
  DependencyExecutionAction,
  DependencyExecutionPlan,
  DependencyExecutionStreamEvent,
  NormalizedDependency,
  UpdateKind,
} from '../DevDoctor.Core/index.ts';
import {StatusIndicator} from './StatusIndicator.tsx';
import {AlertBanner} from './ui/AlertBanner.tsx';
import {ConfirmModal} from './ui/ConfirmModal.tsx';
import {EmptyState} from './ui/EmptyState.tsx';
import {TableSkeleton} from './ui/LoadingSkeleton.tsx';
import {SectionHeader} from './ui/SectionHeader.tsx';

export type ProjectDoctorSection =
  | 'overview'
  | 'dependencies'
  | 'outdated'
  | 'security'
  | 'compatibility'
  | 'recommendations';

interface ProjectDependenciesPanelProps {
  readonly section: Exclude<ProjectDoctorSection, 'overview'>;
  readonly report: DependencyAnalysisReport | null;
  readonly executionPlan?: DependencyExecutionPlan | null;
  readonly loading: boolean;
  readonly error: string | null;
  readonly onExecuteDependencyAction?: (
    planId: string,
    actionId: string,
    onEvent: (event: DependencyExecutionStreamEvent) => void,
  ) => Promise<void>;
}

export function ProjectDependenciesPanel({
  section,
  report,
  executionPlan = null,
  loading,
  error,
  onExecuteDependencyAction,
}: ProjectDependenciesPanelProps) {
  const [search, setSearch] = useState('');
  const [ecosystemFilter, setEcosystemFilter] = useState<'all' | 'nodejs' | 'dotnet'>('all');
  const [kindFilter, setKindFilter] = useState<'all' | 'direct' | 'transitive'>('all');
  const [statusFilter, setStatusFilter] = useState<string>('all');
  const [expandedIds, setExpandedIds] = useState<Record<string, boolean>>({});
  const [copiedId, setCopiedId] = useState<string | null>(null);
  const [pendingApproval, setPendingApproval] = useState<DependencyExecutionAction | null>(null);
  const [activeActionId, setActiveActionId] = useState<string | null>(null);
  const [actionLogsById, setActionLogsById] = useState<
    Record<string, {status: string; message: string; logs: string[]}>
  >({});

  const toggleExpand = (id: string) => {
    setExpandedIds((prev) => ({...prev, [id]: !prev[id]}));
  };

  const copyCommand = async (id: string, command: string) => {
    try {
      await navigator.clipboard.writeText(command);
      setCopiedId(id);
      setTimeout(() => {
        setCopiedId((prev) => (prev === id ? null : prev));
      }, 1800);
    } catch {
      // Clipboard may be unavailable in restricted contexts
    }
  };

  const confirmAndExecute = async (action: DependencyExecutionAction) => {
    if (!executionPlan || !onExecuteDependencyAction) return;
    setPendingApproval(null);
    setActiveActionId(action.actionId);
    setActionLogsById((prev) => ({
      ...prev,
      [action.recommendationId]: {
        status: 'running',
        message: `Starting ${action.displayCommand}...`,
        logs: [],
      },
    }));

    try {
      await onExecuteDependencyAction(executionPlan.planId, action.actionId, (evt) => {
        setActionLogsById((prev) => {
          const existing = prev[action.recommendationId] ?? {
            status: 'running',
            message: '',
            logs: [],
          };
          const nextLogs =
            evt.type === 'log'
              ? [...existing.logs.slice(-24), evt.message]
              : existing.logs;
          return {
            ...prev,
            [action.recommendationId]: {
              status: evt.status ?? existing.status,
              message: evt.message,
              logs: nextLogs,
            },
          };
        });
      });
    } catch (err) {
      setActionLogsById((prev) => {
        const existing = prev[action.recommendationId] ?? {
          status: 'failed',
          message: '',
          logs: [],
        };
        return {
          ...prev,
          [action.recommendationId]: {
            status: 'failed',
            message: err instanceof Error ? err.message : 'Execution failed.',
            logs: existing.logs,
          },
        };
      });
    } finally {
      setActiveActionId(null);
    }
  };

  const filteredDependencies = useMemo(() => {
    if (!report) return [];
    const q = search.trim().toLowerCase();
    return report.dependencies.filter((d) => {
      if (ecosystemFilter !== 'all' && d.ecosystem !== ecosystemFilter) return false;
      if (kindFilter !== 'all' && d.classification !== kindFilter) return false;
      if (statusFilter !== 'all' && d.status !== statusFilter) return false;
      if (!q) return true;
      return (
        d.name.toLowerCase().includes(q) ||
        d.sourceManifest.toLowerCase().includes(q) ||
        (d.resolvedVersion ?? '').toLowerCase().includes(q)
      );
    });
  }, [report, search, ecosystemFilter, kindFilter, statusFilter]);

  const outdatedDeps = useMemo(() => {
    if (!report) return [];
    const q = search.trim().toLowerCase();
    return report.dependencies.filter((d) => {
      if (d.status !== 'outdated' && d.status !== 'deprecated') return false;
      if (ecosystemFilter !== 'all' && d.ecosystem !== ecosystemFilter) return false;
      if (kindFilter !== 'all' && d.classification !== kindFilter) return false;
      if (!q) return true;
      return d.name.toLowerCase().includes(q);
    });
  }, [report, search, ecosystemFilter, kindFilter]);

  const compatibilityDeps = useMemo(() => {
    if (!report) return [];
    const q = search.trim().toLowerCase();
    return report.dependencies.filter((d) => {
      if (d.classification === 'transitive' && d.compatibility === 'unknown' && !d.latestStableVersion) {
        return false;
      }
      if (ecosystemFilter !== 'all' && d.ecosystem !== ecosystemFilter) return false;
      if (!q) return true;
      return d.name.toLowerCase().includes(q);
    });
  }, [report, search, ecosystemFilter]);

  const resetFilters = () => {
    setSearch('');
    setEcosystemFilter('all');
    setKindFilter('all');
    setStatusFilter('all');
  };

  if (loading && !report) {
    return (
      <TableSkeleton
        rows={6}
        columns={6}
        message="Parsing manifests, resolving lockfile versions, and fetching package registry metadata..."
      />
    );
  }

  if (error && !report) {
    return (
      <AlertBanner tone="error" title="Dependency Analysis Error">
        {error}
      </AlertBanner>
    );
  }

  if (!report) {
    return (
      <EmptyState
        icon={<Package className="w-5 h-5" aria-hidden="true" />}
        title="No dependency report available"
        description="Run a project check to inspect package dependencies, compatibility constraints, and security advisories."
      />
    );
  }

  if (section === 'dependencies') {
    return (
      <div className="space-y-4">
        <FilterBar
          search={search}
          onSearch={setSearch}
          ecosystemFilter={ecosystemFilter}
          onEcosystemFilter={setEcosystemFilter}
          kindFilter={kindFilter}
          onKindFilter={setKindFilter}
          statusFilter={statusFilter}
          onStatusFilter={setStatusFilter}
          showStatusFilter
        />

        <section className="bg-white border border-slate-200/90 rounded-lg overflow-hidden shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
          <SectionHeader
            title={`Dependency Inventory (${filteredDependencies.length})`}
            subtitle={
              report.detectedLockfiles.length > 0
                ? `Lockfiles: ${report.detectedLockfiles.join(', ')}`
                : 'No lockfiles detected — showing declared manifest versions only'
            }
          />

          <div className="overflow-x-auto">
            <table className="w-full text-left border-collapse">
              <thead>
                <tr className="bg-slate-50/80 border-b border-slate-200/80 text-[11px] font-semibold uppercase tracking-wider text-slate-500">
                  <th className="py-2.5 px-4">Package</th>
                  <th className="py-2.5 px-4">Ecosystem</th>
                  <th className="py-2.5 px-4">Declared</th>
                  <th className="py-2.5 px-4">Resolved</th>
                  <th className="py-2.5 px-4">Latest Stable</th>
                  <th className="py-2.5 px-4">Compatible</th>
                  <th className="py-2.5 px-4">Kind / Scope</th>
                  <th className="py-2.5 px-4">Status</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-200/70 text-sm">
                {filteredDependencies.length === 0 ? (
                  <tr>
                    <td colSpan={8} className="py-8 px-4 text-center text-xs text-slate-500">
                      <span>No dependencies match the current filters. </span>
                      <button
                        type="button"
                        onClick={resetFilters}
                        className="text-emerald-700 font-medium hover:underline"
                      >
                        Reset filters
                      </button>
                    </td>
                  </tr>
                ) : (
                  filteredDependencies.map((dep) => {
                    const isExpanded = Boolean(expandedIds[dep.id]);
                    return (
                      <Fragment key={dep.id}>
                        <tr className="hover:bg-slate-50/80 transition-colors">
                          <td className="py-2.5 px-4 font-medium text-slate-900">
                            <div className="flex items-center gap-2">
                              <button
                                type="button"
                                onClick={() => toggleExpand(dep.id)}
                                aria-expanded={isExpanded}
                                aria-label={`Details for ${dep.name}`}
                                className="p-1 -ml-1 text-slate-400 hover:text-slate-700 rounded transition-colors"
                              >
                                {isExpanded ? (
                                  <ChevronDown className="w-4 h-4" aria-hidden="true" />
                                ) : (
                                  <ChevronRight className="w-4 h-4" aria-hidden="true" />
                                )}
                              </button>
                              <span className="font-mono text-xs">{dep.name}</span>
                            </div>
                          </td>
                          <td className="py-2.5 px-4 text-xs text-slate-600 whitespace-nowrap">
                            {dep.ecosystem === 'nodejs' ? 'Node.js' : '.NET'}{' '}
                            <span className="font-mono text-slate-400">
                              ({dep.packageManager})
                            </span>
                          </td>
                          <td className="py-2.5 px-4 font-mono tabular-nums text-xs text-slate-700">
                            {dep.declaredVersion ?? '—'}
                          </td>
                          <td className="py-2.5 px-4 font-mono tabular-nums text-xs font-medium text-slate-900">
                            {dep.resolvedVersion ?? '—'}
                          </td>
                          <td className="py-2.5 px-4 font-mono tabular-nums text-xs text-slate-800">
                            {dep.latestStableVersion ?? '—'}
                            {dep.isStale && dep.latestStableVersion && (
                              <span
                                className="ml-1 text-amber-700"
                                title="Cached registry metadata"
                              >
                                (cached)
                              </span>
                            )}
                          </td>
                          <td className="py-2.5 px-4 font-mono tabular-nums text-xs text-slate-800">
                            {dep.latestCompatibleVersion ?? 'Unknown'}
                          </td>
                          <td className="py-2.5 px-4 text-xs text-slate-600 whitespace-nowrap">
                            {dep.classification} · {dep.scope}
                          </td>
                          <td className="py-2.5 px-4">
                            <DependencyStatusBadge dep={dep} />
                          </td>
                        </tr>
                        {isExpanded && (
                          <tr className="bg-slate-50/80">
                            <td colSpan={8} className="px-12 py-3 text-xs space-y-2 border-t border-slate-200/60">
                              <div className="flex flex-wrap gap-x-6 gap-y-1 text-slate-600">
                                <span>
                                  <strong className="text-slate-800">Source Manifest:</strong>{' '}
                                  <span className="font-mono">{dep.sourceManifest}</span>
                                </span>
                                <span>
                                  <strong className="text-slate-800">Lockfile:</strong>{' '}
                                  <span className="font-mono">{dep.lockfilePath ?? 'None'}</span>
                                </span>
                                <span>
                                  <strong className="text-slate-800">Metadata Source:</strong>{' '}
                                  {dep.metadataSource}
                                </span>
                                {dep.latestPrereleaseVersion && (
                                  <span>
                                    <strong className="text-slate-800">Latest Prerelease:</strong>{' '}
                                    <span className="font-mono">{dep.latestPrereleaseVersion}</span>
                                  </span>
                                )}
                              </div>
                              <div className="text-slate-700">
                                <strong className="text-slate-900">Compatibility:</strong>{' '}
                                {dep.compatibilityReason}
                              </div>
                              {dep.parentPackages.length > 0 && (
                                <div className="text-slate-600">
                                  <strong className="text-slate-800">Required By:</strong>{' '}
                                  <span className="font-mono">{dep.parentPackages.join(', ')}</span>
                                </div>
                              )}
                              {dep.deprecatedMessage && (
                                <div className="text-amber-900 bg-amber-50/70 border border-amber-200/80 rounded px-2.5 py-1.5">
                                  <strong>Deprecation Notice:</strong> {dep.deprecatedMessage}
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
        </section>
      </div>
    );
  }

  if (section === 'outdated') {
    return (
      <div className="space-y-4">
        <FilterBar
          search={search}
          onSearch={setSearch}
          ecosystemFilter={ecosystemFilter}
          onEcosystemFilter={setEcosystemFilter}
          kindFilter={kindFilter}
          onKindFilter={setKindFilter}
        />

        <section className="bg-white border border-slate-200/90 rounded-lg overflow-hidden shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
          <SectionHeader
            title={`Outdated & Deprecated Packages (${outdatedDeps.length})`}
            actions={
              <span className="text-xs font-mono tabular-nums text-slate-500">
                {report.summary.majorUpdates} major · {report.summary.minorUpdates} minor ·{' '}
                {report.summary.patchUpdates} patch
              </span>
            }
          />

          <div className="overflow-x-auto">
            <table className="w-full text-left border-collapse">
              <thead>
                <tr className="bg-slate-50/80 border-b border-slate-200/80 text-[11px] font-semibold uppercase tracking-wider text-slate-500">
                  <th className="py-2.5 px-4">Package</th>
                  <th className="py-2.5 px-4">Current</th>
                  <th className="py-2.5 px-4">Compatible Target</th>
                  <th className="py-2.5 px-4">Latest Stable</th>
                  <th className="py-2.5 px-4">Update Type</th>
                  <th className="py-2.5 px-4">Compatibility</th>
                  <th className="py-2.5 px-4 text-right">Action</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-200/70 text-sm">
                {outdatedDeps.length === 0 ? (
                  <tr>
                    <td colSpan={7} className="py-8 px-4 text-center text-xs text-slate-500">
                      {report.offline && report.summary.unknownCompatibility === report.summary.total
                        ? 'No cached outdated package comparisons available offline.'
                        : 'No outdated or deprecated packages found matching current filters.'}
                    </td>
                  </tr>
                ) : (
                  outdatedDeps.map((dep) => {
                    const matchedRec =
                      report.recommendations.find((r) => r.dependencyId === dep.id) ??
                      report.recommendations.find(
                        (r) =>
                          r.packageName.toLowerCase() === dep.name.toLowerCase() &&
                          r.ecosystem === dep.ecosystem &&
                          (!r.sourceManifest || r.sourceManifest === dep.sourceManifest),
                      ) ??
                      report.recommendations.find(
                        (r) =>
                          r.packageName.toLowerCase() === dep.name.toLowerCase() &&
                          r.ecosystem === dep.ecosystem,
                      );
                    return (
                      <tr key={dep.id} className="hover:bg-slate-50/80 transition-colors">
                        <td className="py-2.5 px-4">
                          <div className="font-mono text-xs font-medium text-slate-900">
                            {dep.name}
                          </div>
                          <div className="text-[11px] text-slate-500 font-mono">
                            {dep.classification} · {dep.sourceManifest}
                          </div>
                        </td>
                        <td className="py-2.5 px-4 font-mono tabular-nums text-xs text-slate-700">
                          {dep.resolvedVersion ?? dep.declaredVersion ?? '—'}
                        </td>
                        <td className="py-2.5 px-4 font-mono tabular-nums text-xs font-semibold text-emerald-700">
                          {dep.latestCompatibleVersion ?? 'Unknown'}
                        </td>
                        <td className="py-2.5 px-4 font-mono tabular-nums text-xs text-slate-800">
                          {dep.latestStableVersion ?? '—'}
                        </td>
                        <td className="py-2.5 px-4">
                          <UpdateKindLabel
                            kind={dep.updateKind}
                            deprecated={Boolean(dep.deprecatedMessage)}
                          />
                        </td>
                        <td className="py-2.5 px-4">
                          <StatusIndicator
                            state={
                              dep.compatibility === 'compatible'
                                ? 'satisfied'
                                : dep.compatibility === 'incompatible'
                                  ? 'mismatch'
                                  : 'unknown'
                            }
                            label={
                              dep.compatibility === 'compatible'
                                ? 'Compatible'
                                : dep.compatibility === 'incompatible'
                                  ? 'Out of Range'
                                  : 'Unknown'
                            }
                          />
                        </td>
                        <td className="py-2.5 px-4 text-right">
                          {matchedRec ? (
                            <button
                              type="button"
                              onClick={() => void copyCommand(dep.id, matchedRec.command)}
                              className="inline-flex items-center gap-1.5 px-2.5 py-1 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded hover:bg-slate-50 transition-colors whitespace-nowrap"
                            >
                              {copiedId === dep.id ? (
                                <>
                                  <Check className="w-3 h-3 text-emerald-600" aria-hidden="true" />
                                  <span>Copied</span>
                                </>
                              ) : (
                                <>
                                  <Copy className="w-3 h-3" aria-hidden="true" />
                                  <span>Copy Update</span>
                                </>
                              )}
                            </button>
                          ) : (
                            <span className="text-xs text-slate-400">Manual review</span>
                          )}
                        </td>
                      </tr>
                    );
                  })
                )}
              </tbody>
            </table>
          </div>
        </section>
      </div>
    );
  }

  if (section === 'security') {
    const isClean = report.auditStatus === 'clean';
    const isVuln = report.auditStatus === 'vulnerabilities-found';
    const bannerTone = isClean ? 'success' : isVuln ? 'error' : 'warning';
    const bannerTitle =
      report.auditStatus === 'clean'
        ? 'No Known Vulnerabilities Found'
        : report.auditStatus === 'vulnerabilities-found'
          ? 'Security Vulnerabilities Detected'
          : report.auditStatus === 'incomplete-analysis'
            ? 'Incomplete Security Analysis'
            : 'Security Audit Unavailable';

    return (
      <div className="space-y-4">
        <AlertBanner
          tone={bannerTone}
          title={bannerTitle}
          action={
            <div className="text-[11px] font-mono opacity-80 whitespace-nowrap">
              {report.auditTimestamp
                ? `Audited ${new Date(report.auditTimestamp).toLocaleTimeString()}`
                : 'Not scanned'}
              {report.auditSources.length > 0 && ` · ${report.auditSources.join(', ')}`}
            </div>
          }
        >
          {report.auditSummary}
        </AlertBanner>

        <section className="bg-white border border-slate-200/90 rounded-lg overflow-hidden shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
          <SectionHeader
            title={`Vulnerability Findings (${report.vulnerabilities.length})`}
            subtitle="Resolved package versions matched against registry and project audit sources"
          />
          <div className="overflow-x-auto">
            <table className="w-full text-left border-collapse">
              <thead>
                <tr className="bg-slate-50/80 border-b border-slate-200/80 text-[11px] font-semibold uppercase tracking-wider text-slate-500">
                  <th className="py-2.5 px-4">Package</th>
                  <th className="py-2.5 px-4">Advisory IDs</th>
                  <th className="py-2.5 px-4">Severity</th>
                  <th className="py-2.5 px-4">Affected</th>
                  <th className="py-2.5 px-4">Vulnerable Range</th>
                  <th className="py-2.5 px-4">Patched</th>
                  <th className="py-2.5 px-4">Scope &amp; Source</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-200/70 text-sm">
                {report.vulnerabilities.length === 0 ? (
                  <tr>
                    <td colSpan={7} className="py-8 px-4 text-center text-xs text-slate-500">
                      {isClean
                        ? 'Zero security advisories reported for resolved dependencies.'
                        : report.auditSummary}
                    </td>
                  </tr>
                ) : (
                  report.vulnerabilities.map((v) => (
                    <tr key={v.id} className="hover:bg-slate-50/80 transition-colors">
                      <td className="py-2.5 px-4">
                        <div className="font-mono text-xs font-semibold text-slate-900">
                          {v.packageName}
                        </div>
                        <div className="text-xs text-slate-500">{v.title}</div>
                      </td>
                      <td className="py-2.5 px-4 font-mono text-xs text-slate-700">
                        {v.advisoryIds.join(', ') || 'Advisory'}
                      </td>
                      <td className="py-2.5 px-4">
                        <StatusIndicator
                          state={
                            v.severity === 'critical' || v.severity === 'high'
                              ? 'failed'
                              : v.severity === 'moderate'
                                ? 'warning'
                                : 'unknown'
                          }
                          label={v.severity.toUpperCase()}
                        />
                      </td>
                      <td className="py-2.5 px-4 font-mono tabular-nums text-xs text-slate-700">
                        {v.affectedVersion ?? '—'}
                      </td>
                      <td className="py-2.5 px-4 font-mono text-xs text-slate-600">
                        {v.vulnerableRange}
                      </td>
                      <td className="py-2.5 px-4 font-mono tabular-nums text-xs font-semibold text-emerald-700">
                        {v.patchedVersion ?? 'None listed'}
                      </td>
                      <td className="py-2.5 px-4 text-xs text-slate-600">
                        <div>{v.classification}</div>
                        <div className="text-slate-400 font-mono text-[11px]">{v.source}</div>
                      </td>
                    </tr>
                  ))
                )}
              </tbody>
            </table>
          </div>
        </section>
      </div>
    );
  }

  if (section === 'compatibility') {
    return (
      <div className="space-y-4">
        <FilterBar
          search={search}
          onSearch={setSearch}
          ecosystemFilter={ecosystemFilter}
          onEcosystemFilter={setEcosystemFilter}
          kindFilter={kindFilter}
          onKindFilter={setKindFilter}
        />

        <section className="bg-white border border-slate-200/90 rounded-lg overflow-hidden shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
          <SectionHeader
            title={`Version Compatibility Assessment (${compatibilityDeps.length})`}
            actions={
              <span className="text-xs font-mono tabular-nums text-slate-500">
                {report.summary.compatibleUpdates} safe updates ·{' '}
                {report.summary.unknownCompatibility} unknown
              </span>
            }
          />

          <div className="overflow-x-auto">
            <table className="w-full text-left border-collapse">
              <thead>
                <tr className="bg-slate-50/80 border-b border-slate-200/80 text-[11px] font-semibold uppercase tracking-wider text-slate-500">
                  <th className="py-2.5 px-4">Package</th>
                  <th className="py-2.5 px-4">Declared Range</th>
                  <th className="py-2.5 px-4">Compatible Target</th>
                  <th className="py-2.5 px-4">Latest Stable</th>
                  <th className="py-2.5 px-4">Status</th>
                  <th className="py-2.5 px-4">Compatibility Reasoning</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-200/70 text-sm">
                {compatibilityDeps.length === 0 ? (
                  <tr>
                    <td colSpan={6} className="py-8 px-4 text-center text-xs text-slate-500">
                      No package compatibility data available for the current filters.
                    </td>
                  </tr>
                ) : (
                  compatibilityDeps.map((dep) => (
                    <tr key={dep.id} className="hover:bg-slate-50/80 transition-colors">
                      <td className="py-2.5 px-4 font-mono text-xs font-medium text-slate-900">
                        {dep.name}
                      </td>
                      <td className="py-2.5 px-4 font-mono text-xs text-slate-700">
                        {dep.declaredVersion ?? 'Transitive (unbounded)'}
                      </td>
                      <td className="py-2.5 px-4 font-mono tabular-nums text-xs font-medium text-emerald-700">
                        {dep.latestCompatibleVersion ?? 'Unknown'}
                      </td>
                      <td className="py-2.5 px-4 font-mono tabular-nums text-xs text-slate-700">
                        {dep.latestStableVersion ?? '—'}
                      </td>
                      <td className="py-2.5 px-4">
                        <StatusIndicator
                          state={
                            dep.compatibility === 'compatible'
                              ? 'satisfied'
                              : dep.compatibility === 'incompatible'
                                ? 'mismatch'
                                : 'unknown'
                          }
                          label={
                            dep.compatibility === 'compatible'
                              ? 'Compatible'
                              : dep.compatibility === 'incompatible'
                                ? 'Outside Range'
                                : 'Unknown'
                          }
                        />
                      </td>
                      <td className="py-2.5 px-4 text-xs text-slate-600">
                        {dep.compatibilityReason}
                      </td>
                    </tr>
                  ))
                )}
              </tbody>
            </table>
          </div>
        </section>
      </div>
    );
  }

  // Recommendations section
  return (
    <div className="space-y-4">
      <AlertBanner tone="info" title="Approval-Gated Dependency Remediation">
        Commands never run automatically. Copy any command manually or click Apply Update to review and confirm execution with automatic re-verification.
      </AlertBanner>

      <ConfirmModal
        open={Boolean(pendingApproval)}
        titleId="dep-approve-title"
        title="Approve Dependency Update"
        description="Review the exact command and target directory before applying changes."
        onClose={() => setPendingApproval(null)}
        footer={
          <>
            <button
              type="button"
              onClick={() => setPendingApproval(null)}
              className="px-3 py-1.5 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded-md hover:bg-slate-50"
            >
              Cancel
            </button>
            <button
              type="button"
              onClick={() => pendingApproval && void confirmAndExecute(pendingApproval)}
              className="inline-flex items-center gap-1.5 px-3.5 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700"
            >
              <Play className="w-3 h-3" aria-hidden="true" />
              <span>Confirm &amp; Apply</span>
            </button>
          </>
        }
      >
        {pendingApproval && (
          <div className="space-y-3.5">
            <div className="space-y-2 text-xs bg-slate-50 border border-slate-200/80 rounded-md p-3">
              <div className="flex justify-between gap-4">
                <span className="text-slate-500">Package</span>
                <span className="font-mono font-semibold text-slate-900">
                  {pendingApproval.packageName}
                </span>
              </div>
              {pendingApproval.currentVersion && pendingApproval.targetVersion && (
                <div className="flex justify-between gap-4">
                  <span className="text-slate-500">Version Change</span>
                  <span className="font-mono text-slate-900">
                    {pendingApproval.currentVersion} → {pendingApproval.targetVersion}
                  </span>
                </div>
              )}
              <div className="flex justify-between gap-4">
                <span className="text-slate-500">Working Directory</span>
                <span className="font-mono text-slate-700 truncate">
                  {pendingApproval.workingDirectory}
                </span>
              </div>
            </div>

            <div className="bg-[#12141a] text-slate-100 font-mono text-xs rounded-md px-3.5 py-2.5 overflow-x-auto flex items-center gap-2">
              <Terminal className="w-3.5 h-3.5 text-emerald-400 shrink-0" aria-hidden="true" />
              <span>{pendingApproval.displayCommand}</span>
            </div>

            {pendingApproval.breakingChangeWarning && (
              <AlertBanner tone="warning">
                {pendingApproval.breakingChangeWarning}
              </AlertBanner>
            )}
          </div>
        )}
      </ConfirmModal>

      {report.recommendations.length === 0 ? (
        <EmptyState
          icon={<ShieldCheck className="w-5 h-5 text-emerald-600" aria-hidden="true" />}
          title="No pending dependency updates"
          description="All inspected packages and lockfiles are aligned with current project constraints."
        />
      ) : (
        <div className="space-y-3">
          {report.recommendations.map((rec) => {
            const action = executionPlan?.actions.find(
              (a) => a.recommendationId === rec.id,
            );
            const execState = actionLogsById[rec.id];
            const canApply =
              Boolean(action?.canAutoExecute) &&
              Boolean(onExecuteDependencyAction) &&
              !report.offline &&
              activeActionId === null;

            return (
              <div
                key={rec.id}
                className="bg-white border border-slate-200/90 rounded-lg p-4 space-y-3 shadow-[0_1px_2px_rgba(15,23,42,0.03)]"
              >
                <div className="flex flex-wrap items-start justify-between gap-3">
                  <div className="space-y-1 min-w-0 flex-1">
                    <div className="flex flex-wrap items-center gap-2">
                      <span className="font-mono text-sm font-semibold text-slate-900">
                        {rec.packageName}
                      </span>
                      <StatusIndicator
                        state={
                          rec.severity === 'critical' || rec.severity === 'high'
                            ? 'failed'
                            : rec.severity === 'warning'
                              ? 'warning'
                              : 'satisfied'
                        }
                        label={rec.category.toUpperCase()}
                      />
                      {rec.currentVersion && rec.recommendedVersion && (
                        <span className="font-mono tabular-nums text-xs text-slate-600">
                          {rec.currentVersion} → {rec.recommendedVersion}
                        </span>
                      )}
                    </div>
                    <p className="text-xs text-slate-600 leading-relaxed">
                      {rec.explanation}
                    </p>
                  </div>

                  <div className="flex items-center gap-2 shrink-0">
                    <button
                      type="button"
                      onClick={() => void copyCommand(rec.id, rec.command)}
                      className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded-md hover:bg-slate-50 transition-colors whitespace-nowrap"
                    >
                      {copiedId === rec.id ? (
                        <>
                          <Check className="w-3.5 h-3.5 text-emerald-600" aria-hidden="true" />
                          <span>Copied</span>
                        </>
                      ) : (
                        <>
                          <Copy className="w-3.5 h-3.5" aria-hidden="true" />
                          <span>Copy Command</span>
                        </>
                      )}
                    </button>

                    {action?.canAutoExecute && onExecuteDependencyAction && (
                      <button
                        type="button"
                        disabled={!canApply}
                        onClick={() => setPendingApproval(action)}
                        className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 disabled:opacity-50 transition-colors whitespace-nowrap"
                      >
                        <Play className="w-3 h-3" aria-hidden="true" />
                        <span>
                          {activeActionId === action.actionId
                            ? 'Applying...'
                            : 'Apply Update'}
                        </span>
                      </button>
                    )}
                  </div>
                </div>

                <div className="bg-[#12141a] text-slate-100 font-mono text-xs rounded-md px-3.5 py-2.5 overflow-x-auto">
                  {rec.command}
                </div>

                {action && !action.canAutoExecute && action.reasonUnavailable && (
                  <div className="text-xs text-slate-500">
                    Manual step: {action.reasonUnavailable}
                  </div>
                )}

                {execState && (
                  <div className="bg-slate-50 border border-slate-200/80 rounded-md p-3 space-y-2">
                    <div className="flex items-center justify-between gap-2 text-xs">
                      <span className="font-medium text-slate-800">{execState.message}</span>
                      <StatusIndicator
                        state={
                          execState.status === 'verified'
                            ? 'verified'
                            : execState.status === 'failed'
                              ? 'failed'
                              : execState.status === 'running'
                                ? 'running'
                                : 'warning'
                        }
                        label={
                          execState.status === 'inconclusive'
                            ? 'INCONCLUSIVE'
                            : execState.status.toUpperCase()
                        }
                      />
                    </div>
                    {execState.logs.length > 0 && (
                      <pre className="bg-[#12141a] text-slate-200 rounded p-2.5 text-[11px] font-mono max-h-32 overflow-y-auto whitespace-pre-wrap">
                        {execState.logs.join('\n')}
                      </pre>
                    )}
                  </div>
                )}

                <div className="flex flex-wrap items-center justify-between gap-2 text-xs text-slate-500 pt-0.5">
                  <span>
                    <strong className="text-slate-700">Impact:</strong> {rec.expectedImpact}
                  </span>
                  <span className="font-mono text-[11px]">Source: {rec.source}</span>
                </div>

                {rec.breakingChangeWarning && (
                  <div className="flex items-start gap-2 text-xs text-amber-900 bg-amber-50/80 border border-amber-200 rounded-md px-3 py-2">
                    <AlertTriangle className="w-3.5 h-3.5 text-amber-600 shrink-0 mt-0.5" aria-hidden="true" />
                    <span>{rec.breakingChangeWarning}</span>
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
}

function DependencyStatusBadge({dep}: {dep: NormalizedDependency}) {
  if (dep.status === 'deprecated') {
    return <StatusIndicator state="warning" label="Deprecated" />;
  }
  if (dep.status === 'outdated') {
    return <StatusIndicator state="mismatch" label={`Outdated (${dep.updateKind})`} />;
  }
  if (dep.status === 'up-to-date') {
    return <StatusIndicator state="satisfied" label="Up to Date" />;
  }
  if (dep.status === 'missing-lockfile') {
    return <StatusIndicator state="warning" label="No Lockfile" />;
  }
  return <StatusIndicator state="unknown" label="Unknown" />;
}

function UpdateKindLabel({kind, deprecated}: {kind: UpdateKind; deprecated: boolean}) {
  if (deprecated) {
    return <span className="text-xs font-medium text-amber-700">Deprecated</span>;
  }
  const color =
    kind === 'major'
      ? 'text-red-700'
      : kind === 'minor'
        ? 'text-amber-700'
        : 'text-emerald-700';
  return <span className={`text-xs font-mono font-semibold uppercase ${color}`}>{kind}</span>;
}

function FilterBar({
  search,
  onSearch,
  ecosystemFilter,
  onEcosystemFilter,
  kindFilter,
  onKindFilter,
  statusFilter,
  onStatusFilter,
  showStatusFilter = false,
}: {
  search: string;
  onSearch: (v: string) => void;
  ecosystemFilter: 'all' | 'nodejs' | 'dotnet';
  onEcosystemFilter: (v: 'all' | 'nodejs' | 'dotnet') => void;
  kindFilter: 'all' | 'direct' | 'transitive';
  onKindFilter: (v: 'all' | 'direct' | 'transitive') => void;
  statusFilter?: string;
  onStatusFilter?: (v: string) => void;
  showStatusFilter?: boolean;
}) {
  return (
    <div className="bg-white border border-slate-200/90 rounded-lg p-3 flex flex-wrap items-center gap-2.5 shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
      <div className="relative flex-1 min-w-[200px]">
        <Search
          className="w-3.5 h-3.5 text-slate-400 absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none"
          aria-hidden="true"
        />
        <input
          type="text"
          value={search}
          onChange={(e) => onSearch(e.target.value)}
          placeholder="Search packages or manifests..."
          aria-label="Search packages"
          className="w-full pl-8 pr-3 py-1.5 text-xs border border-slate-200 rounded-md bg-slate-50/50 focus:bg-white focus:outline-none focus:border-emerald-600 transition-colors"
        />
      </div>

      <select
        value={ecosystemFilter}
        onChange={(e) => onEcosystemFilter(e.target.value as 'all' | 'nodejs' | 'dotnet')}
        aria-label="Filter by ecosystem"
        className="px-2.5 py-1.5 text-xs border border-slate-200 rounded-md bg-white text-slate-700 focus:outline-none focus:border-emerald-600"
      >
        <option value="all">All Ecosystems</option>
        <option value="nodejs">Node.js</option>
        <option value="dotnet">.NET</option>
      </select>

      <select
        value={kindFilter}
        onChange={(e) => onKindFilter(e.target.value as 'all' | 'direct' | 'transitive')}
        aria-label="Filter by dependency classification"
        className="px-2.5 py-1.5 text-xs border border-slate-200 rounded-md bg-white text-slate-700 focus:outline-none focus:border-emerald-600"
      >
        <option value="all">Direct &amp; Transitive</option>
        <option value="direct">Direct Only</option>
        <option value="transitive">Transitive Only</option>
      </select>

      {showStatusFilter && onStatusFilter && (
        <select
          value={statusFilter}
          onChange={(e) => onStatusFilter(e.target.value)}
          aria-label="Filter by dependency status"
          className="px-2.5 py-1.5 text-xs border border-slate-200 rounded-md bg-white text-slate-700 focus:outline-none focus:border-emerald-600"
        >
          <option value="all">All Statuses</option>
          <option value="outdated">Outdated</option>
          <option value="deprecated">Deprecated</option>
          <option value="up-to-date">Up to Date</option>
          <option value="missing-lockfile">Missing Lockfile</option>
          <option value="unknown">Unknown</option>
        </select>
      )}
    </div>
  );
}
