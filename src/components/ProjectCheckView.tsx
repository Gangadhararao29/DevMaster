import {Fragment, useEffect, useState} from 'react';
import {
  ArrowUpRight,
  ChevronDown,
  ChevronRight,
  Cpu,
  FolderSearch,
  Package,
  Play,
  RefreshCw,
  ShieldAlert,
  Sparkles,
  Wrench,
} from 'lucide-react';
import type {
  DependencyAnalysisReport,
  DependencyExecutionPlan,
  DependencyExecutionStreamEvent,
  ProjectAnalysisReport,
  RemediationPlan,
} from '../DevDoctor.Core/index.ts';
import {
  ProjectDependenciesPanel,
  type ProjectDoctorSection,
} from './ProjectDependenciesPanel.tsx';
import {StatusIndicator, type SemanticState} from './StatusIndicator.tsx';
import {AlertBanner} from './ui/AlertBanner.tsx';
import {EmptyState} from './ui/EmptyState.tsx';
import {MetricGridSkeleton, TableSkeleton} from './ui/LoadingSkeleton.tsx';
import {MetricCard} from './ui/MetricCard.tsx';
import {SectionHeader} from './ui/SectionHeader.tsx';
import {ToolIcon} from './ui/ToolIcon.tsx';

interface ProjectCheckViewProps {
  readonly defaultProjectPath: string;
  readonly report: ProjectAnalysisReport | null;
  readonly plan: RemediationPlan | null;
  readonly checking: boolean;
  readonly error: string | null;
  readonly dependencyReport?: DependencyAnalysisReport | null;
  readonly dependencyPlan?: DependencyExecutionPlan | null;
  readonly dependencyLoading?: boolean;
  readonly dependencyError?: string | null;
  readonly onRunCheck: (
    folderPath: string,
    options?: {offline?: boolean; refreshMetadata?: boolean},
  ) => Promise<void>;
  readonly onRefreshDependencies?: (
    folderPath: string,
    options?: {offline?: boolean; refreshMetadata?: boolean},
  ) => Promise<void>;
  readonly onExecuteDependencyAction?: (
    planId: string,
    actionId: string,
    onEvent: (event: DependencyExecutionStreamEvent) => void,
  ) => Promise<void>;
  readonly onOpenInSetupAssistant: (plan: RemediationPlan) => void;
}

export function ProjectCheckView({
  defaultProjectPath,
  report,
  plan,
  checking,
  error,
  dependencyReport = null,
  dependencyPlan = null,
  dependencyLoading = false,
  dependencyError = null,
  onRunCheck,
  onRefreshDependencies,
  onExecuteDependencyAction,
  onOpenInSetupAssistant,
}: ProjectCheckViewProps) {
  const [folderInput, setFolderInput] = useState(defaultProjectPath);
  const [offlineMode, setOfflineMode] = useState(false);
  const [activeSection, setActiveSection] = useState<ProjectDoctorSection>('overview');
  const [expandedRows, setExpandedRows] = useState<Record<string, boolean>>({});
  const [showAllWarnings, setShowAllWarnings] = useState(false);

  useEffect(() => {
    if (defaultProjectPath && !folderInput) {
      setFolderInput(defaultProjectPath);
    }
  }, [defaultProjectPath, folderInput]);

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    if (!folderInput.trim()) return;
    void onRunCheck(folderInput.trim(), {offline: offlineMode});
  };

  const toggleRow = (id: string) => {
    setExpandedRows((prev) => ({...prev, [id]: !prev[id]}));
  };

  const auditIncomplete =
    dependencyReport?.auditStatus === 'incomplete-analysis' ||
    dependencyReport?.auditStatus === 'scan-unavailable';

  const sections: ReadonlyArray<{
    id: ProjectDoctorSection;
    label: string;
    count?: number | string;
    attention?: 'danger' | 'warning';
  }> = [
    {id: 'overview', label: 'Overview', count: report?.checks.length},
    {id: 'dependencies', label: 'Dependencies', count: dependencyReport?.summary.total},
    {
      id: 'outdated',
      label: 'Outdated',
      count: dependencyReport?.summary.outdated,
      attention:
        (dependencyReport?.summary.majorUpdates ?? 0) > 0 ||
        (dependencyReport?.summary.deprecated ?? 0) > 0
          ? 'warning'
          : undefined,
    },
    {
      id: 'security',
      label: 'Security',
      count: auditIncomplete
        ? dependencyReport?.summary.vulnerabilitiesTotal
          ? `${dependencyReport.summary.vulnerabilitiesTotal}!`
          : '!'
        : dependencyReport?.summary.vulnerabilitiesTotal,
      attention:
        dependencyReport?.auditStatus === 'vulnerabilities-found'
          ? 'danger'
          : auditIncomplete
            ? 'warning'
            : undefined,
    },
    {id: 'compatibility', label: 'Compatibility'},
    {
      id: 'recommendations',
      label: 'Recommendations',
      count: dependencyReport?.recommendations.length,
    },
  ];

  const allWarnings = [
    ...(report?.warnings ?? []),
    ...(dependencyReport?.warnings ?? []),
  ];
  const visibleWarnings = showAllWarnings ? allWarnings : allWarnings.slice(0, 3);

  const satisfiedChecks =
    report?.checks.filter((c) => c.status === 'satisfied').length ?? 0;

  return (
    <div className="space-y-5">
      {/* Project Selection & Analysis Bar */}
      <form
        onSubmit={handleSubmit}
        className="bg-white border border-slate-200/90 rounded-lg p-4 sm:p-5 space-y-3.5 shadow-[0_1px_2px_rgba(15,23,42,0.03)]"
      >
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div>
            <h2 className="text-sm font-semibold text-slate-900">
              Analyze Local Project
            </h2>
            <p className="text-xs text-slate-500 mt-0.5">
              Read-only runtime, manifest, lockfile, version compatibility, and advisory analysis. Project scripts are never executed.
            </p>
          </div>
          <div className="flex flex-wrap items-center gap-4">
            <label className="inline-flex items-center gap-2 text-xs text-slate-700 select-none">
              <input
                type="checkbox"
                checked={offlineMode}
                onChange={(e) => setOfflineMode(e.target.checked)}
                className="rounded border-slate-300 text-emerald-600 focus:ring-emerald-600"
              />
              <span>Offline / Cache Only</span>
            </label>
            {defaultProjectPath && folderInput !== defaultProjectPath && (
              <button
                type="button"
                onClick={() => setFolderInput(defaultProjectPath)}
                className="text-xs font-medium text-emerald-700 hover:text-emerald-800 hover:underline whitespace-nowrap"
              >
                Use Current Workspace
              </button>
            )}
          </div>
        </div>

        <div className="flex flex-wrap items-center gap-2.5">
          <div className="relative flex-1 min-w-[260px]">
            <FolderSearch
              className="w-4 h-4 text-slate-400 absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none"
              aria-hidden="true"
            />
            <input
              type="text"
              value={folderInput}
              onChange={(e) => setFolderInput(e.target.value)}
              placeholder="C:\Repos\MyProject or /path/to/repo"
              aria-label="Project folder path"
              className="w-full pl-9 pr-3 py-2 text-xs font-mono border border-slate-200 rounded-md bg-slate-50/50 focus:bg-white focus:outline-none focus:border-emerald-600 transition-colors"
            />
          </div>

          <button
            type="submit"
            disabled={checking || !folderInput.trim()}
            className="inline-flex items-center gap-1.5 px-4 py-2 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 disabled:opacity-50 transition-colors whitespace-nowrap shadow-xs"
          >
            <Play className="w-3.5 h-3.5" aria-hidden="true" />
            <span>{checking ? 'Analyzing...' : 'Check Project'}</span>
          </button>

          {dependencyReport && onRefreshDependencies && (
            <button
              type="button"
              disabled={dependencyLoading || !folderInput.trim()}
              onClick={() =>
                void onRefreshDependencies(folderInput.trim(), {
                  offline: offlineMode,
                  refreshMetadata: !offlineMode,
                })
              }
              className="inline-flex items-center gap-1.5 px-3 py-2 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded-md hover:bg-slate-50 disabled:opacity-50 transition-colors whitespace-nowrap"
            >
              <RefreshCw
                className={`w-3.5 h-3.5 ${dependencyLoading ? 'animate-spin' : ''}`}
                aria-hidden="true"
              />
              <span>Refresh Registry</span>
            </button>
          )}
        </div>
      </form>

      {error && (
        <AlertBanner tone="error" title="Project Analysis Failed">
          {error}
        </AlertBanner>
      )}

      {checking && !report && (
        <div className="space-y-4">
          <MetricGridSkeleton count={4} />
          <TableSkeleton
            rows={5}
            columns={5}
            message="Inspecting project manifests, lockfiles, and runtime constraints..."
          />
        </div>
      )}

      {!report && !checking && (
        <EmptyState
          icon={<FolderSearch className="w-5 h-5" aria-hidden="true" />}
          title="Select a project folder to inspect runtimes and dependencies"
          description="Project Doctor checks toolchain requirements, parses Node.js and .NET lockfiles, compares latest stable and compatible versions, and prepares copyable upgrade commands."
          action={
            defaultProjectPath && (
              <button
                type="button"
                onClick={() => {
                  setFolderInput(defaultProjectPath);
                  void onRunCheck(defaultProjectPath, {offline: offlineMode});
                }}
                className="inline-flex items-center gap-1.5 px-4 py-2 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 transition-colors"
              >
                <Play className="w-3.5 h-3.5" aria-hidden="true" />
                <span>Check Current Folder</span>
              </button>
            )
          }
        />
      )}

      {report && (
        <>
          {/* Project Health Summary Metrics */}
          <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-5 gap-3">
            <MetricCard
              label="Runtime Checks"
              value={`${satisfiedChecks} / ${report.checks.length}`}
              tone={report.ready ? 'default' : 'warning'}
              onClick={() => setActiveSection('overview')}
              status={
                <StatusIndicator
                  state={report.ready ? 'satisfied' : 'mismatch'}
                  label={report.ready ? 'Ready' : 'Action Needed'}
                />
              }
              detail={
                report.ready
                  ? 'Workstation matches project constraints'
                  : `${report.checks.length - satisfiedChecks} requirement mismatch`
              }
              icon={<Cpu className="w-4 h-4" aria-hidden="true" />}
            />

            <MetricCard
              label="Dependencies"
              value={
                dependencyLoading && !dependencyReport
                  ? '…'
                  : (dependencyReport?.summary.total ?? 0)
              }
              onClick={() => setActiveSection('dependencies')}
              detail={
                dependencyReport
                  ? `${dependencyReport.summary.direct} direct · ${dependencyReport.summary.transitive} transitive`
                  : 'Scanning dependency graph'
              }
              icon={<Package className="w-4 h-4" aria-hidden="true" />}
            />

            <MetricCard
              label="Outdated Packages"
              value={
                dependencyLoading && !dependencyReport
                  ? '…'
                  : (dependencyReport?.summary.outdated ?? 0)
              }
              tone={
                dependencyReport &&
                (dependencyReport.summary.majorUpdates > 0 ||
                  dependencyReport.summary.deprecated > 0)
                  ? 'warning'
                  : 'default'
              }
              onClick={() => setActiveSection('outdated')}
              detail={
                dependencyReport
                  ? `${dependencyReport.summary.majorUpdates} major · ${dependencyReport.summary.deprecated} deprecated`
                  : 'Waiting for registry metadata'
              }
              icon={<ArrowUpRight className="w-4 h-4" aria-hidden="true" />}
            />

            <MetricCard
              label="Security Audit"
              tone={
                dependencyReport?.auditStatus === 'vulnerabilities-found'
                  ? 'danger'
                  : dependencyReport && auditIncomplete
                    ? 'warning'
                    : dependencyReport?.auditStatus === 'clean'
                      ? 'success'
                      : 'default'
              }
              onClick={() => setActiveSection('security')}
              value={
                dependencyReport
                  ? dependencyReport.auditStatus === 'clean'
                    ? '0 Found'
                    : dependencyReport.auditStatus === 'vulnerabilities-found'
                      ? `${dependencyReport.summary.vulnerabilitiesTotal} Found`
                      : dependencyReport.auditStatus === 'incomplete-analysis'
                        ? 'Incomplete'
                        : 'Unavailable'
                  : dependencyLoading
                    ? 'Scanning'
                    : 'Not Run'
              }
              status={
                dependencyReport ? (
                  <StatusIndicator
                    state={
                      dependencyReport.auditStatus === 'clean'
                        ? 'healthy'
                        : dependencyReport.auditStatus === 'vulnerabilities-found'
                          ? 'failed'
                          : 'warning'
                    }
                    label={
                      dependencyReport.auditStatus === 'clean'
                        ? 'Verified Clean'
                        : dependencyReport.auditStatus === 'vulnerabilities-found'
                          ? 'At Risk'
                          : dependencyReport.auditStatus === 'incomplete-analysis'
                            ? 'Partial Coverage'
                            : 'Unavailable'
                    }
                  />
                ) : undefined
              }
              detail={
                dependencyReport
                  ? dependencyReport.auditStatus === 'vulnerabilities-found'
                    ? `${dependencyReport.summary.criticalOrHighVulnerabilities} critical/high · ${dependencyReport.auditSources.join(', ')}`
                    : auditIncomplete
                      ? 'Coverage incomplete — cannot confirm clean'
                      : dependencyReport.auditSources.join(', ') || 'Advisory coverage verified'
                  : 'Advisory coverage check'
              }
              icon={
                <ShieldAlert
                  className={`w-4 h-4 ${
                    dependencyReport?.auditStatus === 'vulnerabilities-found'
                      ? 'text-red-600'
                      : auditIncomplete
                        ? 'text-amber-600'
                        : ''
                  }`}
                  aria-hidden="true"
                />
              }
            />

            <MetricCard
              label="Recommendations"
              value={
                dependencyLoading && !dependencyReport
                  ? '…'
                  : (dependencyReport?.recommendations.length ?? 0)
              }
              onClick={() => setActiveSection('recommendations')}
              detail={
                dependencyReport
                  ? `${dependencyReport.summary.compatibleUpdates} compatible · ${
                      dependencyReport.offline ? 'Offline cache' : 'Copy & apply ready'
                    }`
                  : 'Preparing safe upgrade paths'
              }
              icon={<Sparkles className="w-4 h-4 text-emerald-600" aria-hidden="true" />}
            />
          </div>

          {/* Section Sub-navigation & Runtime Remediation Action */}
          <div className="bg-white border border-slate-200/90 rounded-lg px-3 py-2 shadow-[0_1px_2px_rgba(15,23,42,0.03)] flex flex-wrap items-center justify-between gap-3">
            <nav
              className="flex flex-wrap items-center gap-1"
              aria-label="Project Doctor sections"
            >
              {sections.map((sec) => {
                const active = activeSection === sec.id;
                const countTone =
                  sec.attention === 'danger'
                    ? 'text-red-700 font-semibold'
                    : sec.attention === 'warning'
                      ? 'text-amber-700 font-semibold'
                      : 'opacity-75';
                return (
                  <button
                    key={sec.id}
                    type="button"
                    onClick={() => setActiveSection(sec.id)}
                    aria-current={active ? 'page' : undefined}
                    className={`px-3 py-1.5 text-xs font-medium rounded-md transition-colors whitespace-nowrap ${
                      active
                        ? 'bg-emerald-50 text-emerald-800 border border-emerald-200/80'
                        : 'text-slate-600 hover:bg-slate-100 hover:text-slate-900 border border-transparent'
                    }`}
                  >
                    <span>{sec.label}</span>
                    {sec.count !== undefined && (
                      <span className={`ml-1.5 font-mono tabular-nums text-[11px] ${countTone}`}>
                        {sec.count}
                      </span>
                    )}
                  </button>
                );
              })}
            </nav>

            {plan && plan.actions.length > 0 && (
              <button
                type="button"
                onClick={() => onOpenInSetupAssistant(plan)}
                className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 transition-colors whitespace-nowrap"
              >
                <Wrench className="w-3.5 h-3.5" aria-hidden="true" />
                <span>Open Runtime Remediation ({plan.actions.length})</span>
              </button>
            )}
          </div>

          {activeSection === 'overview' ? (
            <div className="space-y-4">
              {/* Project Summary Header */}
              <div className="bg-white border border-slate-200/90 rounded-lg p-4 shadow-[0_1px_2px_rgba(15,23,42,0.03)] space-y-2.5">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div className="flex items-center gap-2.5">
                    <h3 className="text-sm font-semibold text-slate-900">
                      {report.projectName}
                    </h3>
                    <StatusIndicator
                      state={report.ready ? 'satisfied' : 'mismatch'}
                      label={report.ready ? 'Runtime Ready' : 'Mismatch Detected'}
                    />
                  </div>
                  <span className="text-xs font-mono text-slate-500 break-all">
                    {report.projectPath}
                  </span>
                </div>

                <div className="grid grid-cols-1 md:grid-cols-3 gap-3 pt-1 text-xs">
                  <div>
                    <span className="text-slate-500 block">Technologies</span>
                    <span className="font-medium text-slate-900">
                      {report.technologies.length > 0
                        ? report.technologies.join(' · ')
                        : 'None detected'}
                    </span>
                  </div>
                  <div>
                    <span className="text-slate-500 block">Package Managers</span>
                    <span className="font-medium font-mono text-slate-900">
                      {dependencyReport && dependencyReport.packageManagers.length > 0
                        ? dependencyReport.packageManagers.join(', ')
                        : '—'}
                    </span>
                  </div>
                  <div>
                    <span className="text-slate-500 block">Detected Manifests</span>
                    <span className="font-mono text-slate-700 break-all">
                      {report.detectedFiles.length > 0
                        ? report.detectedFiles.join(', ')
                        : 'none'}
                    </span>
                  </div>
                </div>
              </div>

              {/* Priority Security & Dependency Findings Callout on Overview */}
              {dependencyReport &&
                (dependencyReport.auditStatus !== 'clean' ||
                  dependencyReport.recommendations.length > 0) && (
                  <AlertBanner
                    tone={
                      dependencyReport.auditStatus === 'vulnerabilities-found'
                        ? 'error'
                        : auditIncomplete || dependencyReport.summary.majorUpdates > 0
                          ? 'warning'
                          : 'info'
                    }
                    title={
                      dependencyReport.auditStatus === 'vulnerabilities-found'
                        ? `${dependencyReport.summary.vulnerabilitiesTotal} Security Vulnerabilities Found (${dependencyReport.summary.criticalOrHighVulnerabilities} critical/high)`
                        : auditIncomplete
                          ? 'Security Audit Coverage Is Incomplete'
                          : `${dependencyReport.recommendations.length} Recommended Dependency Updates`
                    }
                    action={
                      <div className="flex flex-wrap items-center gap-2">
                        {dependencyReport.auditStatus !== 'clean' && (
                          <button
                            type="button"
                            onClick={() => setActiveSection('security')}
                            className="px-2.5 py-1 text-xs font-medium bg-white border border-slate-300 text-slate-800 rounded hover:bg-slate-50 whitespace-nowrap"
                          >
                            Review Security
                          </button>
                        )}
                        {dependencyReport.summary.outdated > 0 && (
                          <button
                            type="button"
                            onClick={() => setActiveSection('outdated')}
                            className="px-2.5 py-1 text-xs font-medium bg-white border border-slate-300 text-slate-800 rounded hover:bg-slate-50 whitespace-nowrap"
                          >
                            Outdated ({dependencyReport.summary.outdated})
                          </button>
                        )}
                        {dependencyReport.recommendations.length > 0 && (
                          <button
                            type="button"
                            onClick={() => setActiveSection('recommendations')}
                            className="px-2.5 py-1 text-xs font-medium bg-emerald-600 text-white rounded hover:bg-emerald-700 whitespace-nowrap"
                          >
                            View Actions ({dependencyReport.recommendations.length})
                          </button>
                        )}
                      </div>
                    }
                  >
                    {dependencyReport.auditStatus === 'vulnerabilities-found' || auditIncomplete
                      ? dependencyReport.auditSummary
                      : `${dependencyReport.summary.outdated} outdated package(s) identified (${dependencyReport.summary.majorUpdates} major, ${dependencyReport.summary.deprecated} deprecated).`}
                  </AlertBanner>
                )}

              {allWarnings.length > 0 && (
                <AlertBanner
                  tone="warning"
                  title={`Project & Dependency Warnings (${allWarnings.length})`}
                  action={
                    allWarnings.length > 3 ? (
                      <button
                        type="button"
                        onClick={() => setShowAllWarnings((prev) => !prev)}
                        className="text-xs font-medium text-amber-900 underline hover:no-underline whitespace-nowrap"
                      >
                        {showAllWarnings
                          ? 'Show fewer'
                          : `Show all (${allWarnings.length})`}
                      </button>
                    ) : undefined
                  }
                >
                  <ul className="space-y-1 mt-1">
                    {visibleWarnings.map((w, idx) => (
                      <li key={idx}>{w}</li>
                    ))}
                  </ul>
                </AlertBanner>
              )}

              {/* Requirement Comparison Matrix */}
              <section className="bg-white border border-slate-200/90 rounded-lg overflow-hidden shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
                <SectionHeader
                  title="Requirement Comparison Matrix"
                  subtitle="Click any row to inspect resolution details and suggested fixes"
                  actions={
                    <span className="text-xs font-mono tabular-nums text-slate-500">
                      {report.checks.length} rules
                    </span>
                  }
                />
                <div className="overflow-x-auto">
                  <table className="w-full text-left border-collapse">
                    <thead>
                      <tr className="bg-slate-50/80 border-b border-slate-200/80 text-[11px] font-semibold uppercase tracking-wider text-slate-500">
                        <th scope="col" className="py-2.5 px-4">Tool</th>
                        <th scope="col" className="py-2.5 px-4">Source Manifest</th>
                        <th scope="col" className="py-2.5 px-4">Required</th>
                        <th scope="col" className="py-2.5 px-4">Installed</th>
                        <th scope="col" className="py-2.5 px-4">Status</th>
                        <th scope="col" className="py-2.5 px-4">Summary</th>
                      </tr>
                    </thead>
                    <tbody className="divide-y divide-slate-200/70 text-sm">
                      {report.checks.length === 0 ? (
                        <tr>
                          <td colSpan={6} className="py-8 px-4 text-center text-xs text-slate-500">
                            No runtime version requirements declared in supported manifest files.
                          </td>
                        </tr>
                      ) : (
                        report.checks.map((row) => {
                          const isExpanded = Boolean(expandedRows[row.requirement.id]);
                          return (
                            <Fragment key={row.requirement.id}>
                              <tr className="hover:bg-slate-50/80 transition-colors">
                                <td className="py-2.5 px-4">
                                  <div className="flex items-center gap-2">
                                    <button
                                      type="button"
                                      onClick={() => toggleRow(row.requirement.id)}
                                      aria-expanded={isExpanded}
                                      aria-label={`Explain requirement for ${row.requirement.displayName}`}
                                      className="p-1 -ml-1 text-slate-400 hover:text-slate-700 rounded transition-colors"
                                    >
                                      {isExpanded ? (
                                        <ChevronDown className="w-4 h-4" aria-hidden="true" />
                                      ) : (
                                        <ChevronRight className="w-4 h-4" aria-hidden="true" />
                                      )}
                                    </button>
                                    <ToolIcon toolId={row.requirement.toolId} />
                                    <span className="text-xs font-semibold text-slate-900">
                                      {row.requirement.displayName}
                                    </span>
                                  </div>
                                </td>
                                <td className="py-2.5 px-4 font-mono text-xs text-slate-600">
                                  {row.requirement.sourceFile}
                                </td>
                                <td className="py-2.5 px-4 font-mono tabular-nums text-xs text-slate-800">
                                  {row.requirement.requiredExpression}
                                </td>
                                <td className="py-2.5 px-4 font-mono tabular-nums text-xs text-slate-800">
                                  {row.installedVersion ?? '—'}
                                </td>
                                <td className="py-2.5 px-4">
                                  <StatusIndicator state={row.status as SemanticState} />
                                </td>
                                <td className="py-2.5 px-4 text-xs text-slate-600">
                                  {row.summary}
                                </td>
                              </tr>
                              {isExpanded && (
                                <tr className="bg-slate-50/80">
                                  <td colSpan={6} className="px-12 py-3 text-xs space-y-1.5 border-t border-slate-200/60">
                                    <div className="text-slate-700">
                                      <strong className="text-slate-900">Explanation:</strong>{' '}
                                      {row.explanation}
                                    </div>
                                    {row.matchingPath && (
                                      <div className="text-slate-600 font-mono">
                                        Matched Path: {row.matchingPath}
                                      </div>
                                    )}
                                    {row.suggestedResolution && (
                                      <div className="text-emerald-900 bg-emerald-50/80 rounded px-2.5 py-1.5">
                                        <strong className="text-emerald-950">
                                          Suggested Resolution:
                                        </strong>{' '}
                                        {row.suggestedResolution}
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
          ) : (
            <ProjectDependenciesPanel
              section={activeSection}
              report={dependencyReport}
              executionPlan={dependencyPlan}
              loading={dependencyLoading}
              error={dependencyError}
              onExecuteDependencyAction={onExecuteDependencyAction}
            />
          )}
        </>
      )}
    </div>
  );
}
