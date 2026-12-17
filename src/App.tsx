import {useCallback, useEffect, useMemo, useState} from 'react';
import {
  ChevronRight,
  FolderCheck,
  History,
  Layers,
  Menu,
  RefreshCw,
  Stethoscope,
  Wifi,
  WifiOff,
  Wrench,
  X,
} from 'lucide-react';
import type {
  DependencyAnalysisReport,
  DependencyExecutionPlan,
  DependencyExecutionStreamEvent,
  DetectionResult,
  DevelopmentProfile,
  EnvironmentHealthReport,
  PathDiagnosticFinding,
  ProfileValidationReport,
  ProjectAnalysisReport,
  RemediationPlan,
  ToolDefinition,
} from './DevDoctor.Core/index.ts';
import type {
  ExecutionStreamEvent,
  InstallationHistoryEntry,
  ScanHistoryEntry,
  VersionFeedSnapshot,
} from './DevDoctor.Infrastructure/index.ts';
import {DevDoctorApiClient} from './api/devDoctorClient.ts';
import {HistoryExportView} from './components/HistoryExportView.tsx';
import {InventoryView} from './components/InventoryView.tsx';
import {ProjectCheckView} from './components/ProjectCheckView.tsx';
import {SetupAssistantView} from './components/SetupAssistantView.tsx';
import {StatusIndicator, type SemanticState} from './components/StatusIndicator.tsx';

type ActiveTab = 'inventory' | 'check' | 'setup' | 'history';
type ConnectionState = 'connecting' | 'connected' | 'disconnected';

const APP_VERSION = '1.0.0';

export default function App() {
  const api = useMemo(() => new DevDoctorApiClient(), []);
  const [activeTab, setActiveTab] = useState<ActiveTab>('inventory');
  const [mobileNavOpen, setMobileNavOpen] = useState(false);

  const [connectionState, setConnectionState] = useState<ConnectionState>('connecting');
  const [platform, setPlatform] = useState<string>('');
  const [defaultProjectPath, setDefaultProjectPath] = useState('');
  const [catalogue, setCatalogue] = useState<ToolDefinition[]>([]);
  const [detections, setDetections] = useState<DetectionResult[]>([]);
  const [pathFindings, setPathFindings] = useState<PathDiagnosticFinding[]>([]);
  const [health, setHealth] = useState<EnvironmentHealthReport | null>(null);
  const [feeds, setFeeds] = useState<VersionFeedSnapshot | null>(null);
  const [scanLoading, setScanLoading] = useState(true);
  const [scanError, setScanError] = useState<string | null>(null);

  const [projectReport, setProjectReport] = useState<ProjectAnalysisReport | null>(null);
  const [activePlan, setActivePlan] = useState<RemediationPlan | null>(null);
  const [checkLoading, setCheckLoading] = useState(false);
  const [checkError, setCheckError] = useState<string | null>(null);
  const [dependencyReport, setDependencyReport] = useState<DependencyAnalysisReport | null>(null);
  const [dependencyPlan, setDependencyPlan] = useState<DependencyExecutionPlan | null>(null);
  const [dependencyLoading, setDependencyLoading] = useState(false);
  const [dependencyError, setDependencyError] = useState<string | null>(null);

  const [profiles, setProfiles] = useState<DevelopmentProfile[]>([]);
  const [profileReport, setProfileReport] = useState<ProfileValidationReport | null>(null);

  const [history, setHistory] = useState<ScanHistoryEntry[]>([]);
  const [installations, setInstallations] = useState<InstallationHistoryEntry[]>([]);
  const [historyLoading, setHistoryLoading] = useState(false);

  const loadHistory = useCallback(async () => {
    setHistoryLoading(true);
    try {
      const [histRes, instRes] = await Promise.all([
        api.getHistory(25),
        api.getInstallations(25),
      ]);
      setHistory(histRes.entries);
      setInstallations(instRes.entries);
    } catch {
      // History errors surface silently without blocking primary scan.
    } finally {
      setHistoryLoading(false);
    }
  }, [api]);

  const loadProfiles = useCallback(async () => {
    try {
      const res = await api.getProfiles();
      setProfiles(res.profiles);
    } catch {
      // Ignore profile load failure on boot
    }
  }, [api]);

  const runScan = useCallback(
    async (refreshFeeds = false) => {
      setScanLoading(true);
      setScanError(null);
      try {
        const res = await api.runScan(refreshFeeds, true);
        setDetections(res.detections);
        setPathFindings(res.pathFindings);
        setHealth(res.health ?? null);
        setFeeds(res.feeds);
        setPlatform(res.platform);
        setConnectionState('connected');
        void loadHistory();
      } catch (err) {
        setScanError(err instanceof Error ? err.message : 'Machine scan failed.');
        setConnectionState('disconnected');
      } finally {
        setScanLoading(false);
      }
    },
    [api, loadHistory],
  );

  useEffect(() => {
    let active = true;
    const init = async () => {
      try {
        const [healthRes, cat, profRes] = await Promise.all([
          api.getHealth(),
          api.getCatalogue(),
          api.getProfiles(),
        ]);
        if (!active) return;
        setConnectionState(healthRes.ok ? 'connected' : 'disconnected');
        setPlatform(healthRes.platform ?? '');
        setDefaultProjectPath(healthRes.defaultProjectPath ?? '');
        setCatalogue(cat.tools);
        setProfiles(profRes.profiles);
      } catch (err) {
        if (!active) return;
        setConnectionState('disconnected');
        setScanError(
          err instanceof Error ? err.message : 'Failed to connect to local Dev Doctor API.',
        );
      }
      if (active) {
        await runScan(false);
      }
    };
    void init();
    return () => {
      active = false;
    };
  }, [api, runScan]);

  useEffect(() => {
    if (!mobileNavOpen) return;
    const handleKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        setMobileNavOpen(false);
      }
    };
    window.addEventListener('keydown', handleKey);
    return () => window.removeEventListener('keydown', handleKey);
  }, [mobileNavOpen]);

  const runDependencyAnalysis = useCallback(
    async (
      folderPath: string,
      options?: {offline?: boolean; refreshMetadata?: boolean},
    ) => {
      setDependencyLoading(true);
      setDependencyError(null);
      try {
        const res = await api.analyzeDependencies(folderPath, options);
        setDependencyReport(res.report);
        setDependencyPlan(res.executionPlan);
      } catch (err) {
        setDependencyError(
          err instanceof Error ? err.message : 'Dependency analysis failed.',
        );
      } finally {
        setDependencyLoading(false);
      }
    },
    [api],
  );

  const handleExecuteDependencyAction = useCallback(
    async (
      planId: string,
      actionId: string,
      onEvent: (event: DependencyExecutionStreamEvent) => void,
    ) => {
      await api.executeDependencyAction(planId, actionId, (evt) => {
        onEvent(evt);
        if (evt.updatedReport) {
          setDependencyReport(evt.updatedReport);
        }
        if (evt.updatedPlan) {
          setDependencyPlan(evt.updatedPlan);
        }
      });
      void loadHistory();
    },
    [api, loadHistory],
  );

  const handleRunProjectCheck = async (
    folderPath: string,
    options?: {offline?: boolean; refreshMetadata?: boolean},
  ) => {
    setCheckLoading(true);
    setCheckError(null);
    const depPromise = runDependencyAnalysis(folderPath, options);
    try {
      const res = await api.checkProject(folderPath);
      setProjectReport(res.report);
      setActivePlan(res.plan);
      setDetections(res.detections);
      void loadHistory();
    } catch (err) {
      setCheckError(err instanceof Error ? err.message : 'Project check failed.');
    } finally {
      setCheckLoading(false);
    }
    await depPromise;
  };

  const handlePrepareToolInSetup = async (toolId: string) => {
    try {
      const det = detections.find((d) => d.toolId === toolId);
      const actionKind = det?.status === 'unhealthy' ? 'update' : 'install';
      const res = await api.createToolInstallPlan(toolId, {actionKind});
      setActivePlan(res.plan);
      setActiveTab('setup');
    } catch (err) {
      setScanError(err instanceof Error ? err.message : 'Failed to prepare setup plan.');
    }
  };

  const handleCheckProfile = async (profileId: string) => {
    const res = await api.checkProfile(profileId);
    setProfileReport(res.report);
    setActivePlan(res.plan);
    setDetections(res.detections);
    void loadHistory();
  };

  const handleSaveProfile = async (profile: DevelopmentProfile) => {
    await api.saveProfile(profile);
    await loadProfiles();
  };

  const handleExecutePlanAction = async (
    planId: string,
    actionId: string,
    onEvent: (event: ExecutionStreamEvent) => void,
  ) => {
    await api.executePlanAction(planId, actionId, onEvent);
    void loadHistory();
  };

  const attentionToolsCount = detections.filter(
    (d) =>
      d.status === 'missing' ||
      d.status === 'unhealthy' ||
      d.status === 'conflict' ||
      d.warnings.length > 0,
  ).length;

  const projectIssuesCount =
    (projectReport?.checks.filter((c) => c.status !== 'satisfied').length ?? 0) +
    (dependencyReport?.summary.vulnerabilitiesTotal ?? 0);

  const pendingSetupCount = activePlan?.actions.filter(
    (a) => a.status === 'pending-approval' || a.status === 'running',
  ).length ?? 0;

  const navItems: ReadonlyArray<{
    id: ActiveTab;
    label: string;
    icon: typeof Layers;
    badge?: number;
  }> = [
    {
      id: 'inventory',
      label: 'System Overview',
      icon: Layers,
      badge: attentionToolsCount > 0 ? attentionToolsCount : undefined,
    },
    {
      id: 'check',
      label: 'Project Doctor',
      icon: FolderCheck,
      badge: projectIssuesCount > 0 ? projectIssuesCount : undefined,
    },
    {
      id: 'setup',
      label: 'Setup Assistant',
      icon: Wrench,
      badge: pendingSetupCount > 0 ? pendingSetupCount : undefined,
    },
    {
      id: 'history',
      label: 'Reports & History',
      icon: History,
    },
  ];

  const pageMeta: Record<ActiveTab, {title: string; subtitle: string}> = {
    inventory: {
      title: 'System Overview',
      subtitle: 'Workstation runtimes, PATH integrity, and release feeds',
    },
    check: {
      title: 'Project Doctor',
      subtitle: 'Runtime requirements, dependencies, advisories, and safe updates',
    },
    setup: {
      title: 'Setup Assistant',
      subtitle: 'Tool availability, development profiles, and approved plans',
    },
    history: {
      title: 'Reports & History',
      subtitle: 'Environment exports, scan diffs, and remediation audit logs',
    },
  };

  const activeMeta = pageMeta[activeTab];

  const selectTab = (tab: ActiveTab) => {
    setActiveTab(tab);
    setMobileNavOpen(false);
    if (tab === 'history') {
      void loadHistory();
    }
  };

  const sidebarContent = (
    <div className="h-full flex flex-col bg-[#12141a] text-slate-200 select-none">
      {/* Brand header */}
      <div className="h-14 px-4 border-b border-white/[0.08] flex items-center justify-between gap-2 shrink-0">
        <div className="flex items-center gap-2.5 min-w-0">
          <div className="w-7 h-7 rounded-md bg-emerald-500/15 border border-emerald-500/30 text-emerald-400 flex items-center justify-center shrink-0">
            <Stethoscope className="w-4 h-4" aria-hidden="true" />
          </div>
          <div className="min-w-0">
            <div className="text-sm font-semibold tracking-tight text-white truncate font-display">
              Dev Doctor
            </div>
            <div className="text-[11px] text-slate-400 truncate leading-none mt-0.5">
              Workstation Console
            </div>
          </div>
        </div>
        <button
          type="button"
          onClick={() => setMobileNavOpen(false)}
          aria-label="Close navigation menu"
          className="lg:hidden p-1.5 text-slate-400 hover:text-white rounded"
        >
          <X className="w-4 h-4" aria-hidden="true" />
        </button>
      </div>

      {/* Primary navigation */}
      <div className="px-3 pt-4 pb-2 flex-1 overflow-y-auto">
        <div className="px-2.5 pb-2 text-[10px] font-semibold uppercase tracking-wider text-slate-500">
          Workspace
        </div>
        <nav className="space-y-1" aria-label="Primary">
          {navItems.map((item) => {
            const Icon = item.icon;
            const isActive = activeTab === item.id;
            return (
              <button
                key={item.id}
                type="button"
                onClick={() => selectTab(item.id)}
                aria-current={isActive ? 'page' : undefined}
                className={`w-full flex items-center justify-between gap-2.5 px-2.5 py-2 text-[13px] font-medium rounded-md transition-colors ${
                  isActive
                    ? 'bg-white/[0.08] text-white border border-white/[0.08]'
                    : 'text-slate-400 hover:bg-white/[0.04] hover:text-slate-200 border border-transparent'
                }`}
              >
                <span className="flex items-center gap-2.5 min-w-0">
                  <Icon
                    className={`w-4 h-4 shrink-0 ${
                      isActive ? 'text-emerald-400' : 'text-slate-500'
                    }`}
                    aria-hidden="true"
                  />
                  <span className="truncate">{item.label}</span>
                </span>
                {item.badge !== undefined && (
                  <span
                    className={`font-mono tabular-nums text-[11px] px-1.5 py-0.5 rounded ${
                      isActive
                        ? 'bg-emerald-500/20 text-emerald-300'
                        : 'bg-white/[0.06] text-slate-400'
                    }`}
                  >
                    {item.badge}
                  </span>
                )}
              </button>
            );
          })}
        </nav>
      </div>

      {/* Bottom footer: version + connection status */}
      <div className="px-4 py-3.5 border-t border-white/[0.08] space-y-2 text-xs shrink-0">
        <div className="flex items-center justify-between gap-2">
          <span className="inline-flex items-center gap-1.5 text-slate-300">
            {connectionState === 'connected' ? (
              <Wifi className="w-3.5 h-3.5 text-emerald-400 shrink-0" aria-hidden="true" />
            ) : (
              <WifiOff
                className={`w-3.5 h-3.5 shrink-0 ${
                  connectionState === 'connecting' ? 'text-slate-400' : 'text-red-400'
                }`}
                aria-hidden="true"
              />
            )}
            <span className="truncate">
              {connectionState === 'connected'
                ? 'Local API Ready'
                : connectionState === 'connecting'
                  ? 'Connecting...'
                  : 'API Disconnected'}
            </span>
          </span>
          {platform && (
            <span className="font-mono text-[11px] text-slate-400">{platform}</span>
          )}
        </div>
        <div className="flex items-center justify-between text-[11px] text-slate-500 font-mono">
          <span>Dev Doctor</span>
          <span>v{APP_VERSION}</span>
        </div>
      </div>
    </div>
  );

  return (
    <div className="min-h-screen bg-slate-50 text-slate-900 flex">
      {/* Desktop persistent sidebar */}
      <aside className="hidden lg:block w-64 shrink-0 border-r border-slate-900/10 sticky top-0 h-screen">
        {sidebarContent}
      </aside>

      {/* Mobile slide-over navigation */}
      {mobileNavOpen && (
        <div
          className="fixed inset-0 z-50 lg:hidden flex"
          role="dialog"
          aria-modal="true"
          aria-label="Navigation menu"
        >
          <div
            className="fixed inset-0 bg-slate-950/60"
            onClick={() => setMobileNavOpen(false)}
          />
          <aside className="relative z-10 w-64 max-w-[80vw] h-full shadow-2xl">
            {sidebarContent}
          </aside>
        </div>
      )}

      {/* Main workspace column */}
      <div className="flex-1 min-w-0 flex flex-col">
        <header className="h-14 bg-white border-b border-slate-200/90 px-4 sm:px-6 flex items-center justify-between gap-4 sticky top-0 z-30">
          <div className="flex items-center gap-3 min-w-0">
            <button
              type="button"
              onClick={() => setMobileNavOpen(true)}
              aria-label="Open navigation menu"
              className="lg:hidden p-1.5 -ml-1.5 text-slate-600 hover:text-slate-900 hover:bg-slate-100 rounded-md"
            >
              <Menu className="w-5 h-5" aria-hidden="true" />
            </button>

            <div className="flex items-center gap-2 min-w-0">
              <span className="hidden sm:inline text-xs font-medium text-slate-400">
                Workstation
              </span>
              <ChevronRight className="hidden sm:inline w-3.5 h-3.5 text-slate-300 shrink-0" aria-hidden="true" />
              <h1 className="text-sm font-semibold text-slate-900 truncate">
                {activeMeta.title}
              </h1>
              <span className="hidden md:inline text-xs text-slate-400 truncate">
                · {activeMeta.subtitle}
              </span>
            </div>
          </div>

          <div className="flex items-center gap-3 shrink-0">
            {health && (
              <div className="hidden sm:flex items-center gap-2">
                <StatusIndicator
                  state={health.overallStatus as SemanticState}
                  label={
                    health.overallStatus === 'healthy'
                      ? 'System Healthy'
                      : health.overallStatus === 'degraded'
                        ? 'System Degraded'
                        : 'Action Needed'
                  }
                />
              </div>
            )}

            <button
              type="button"
              onClick={() => runScan(false)}
              disabled={scanLoading}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 disabled:opacity-50 transition-colors whitespace-nowrap shrink-0 shadow-xs"
            >
              <RefreshCw
                className={`w-3.5 h-3.5 ${scanLoading ? 'animate-spin' : ''}`}
                aria-hidden="true"
              />
              <span>{scanLoading ? 'Scanning...' : 'Quick Scan'}</span>
            </button>
          </div>
        </header>

        <main className="flex-1 p-4 sm:p-6 max-w-7xl w-full mx-auto">
          {activeTab === 'inventory' && (
            <InventoryView
              detections={detections}
              catalogue={catalogue}
              pathFindings={pathFindings}
              health={health}
              feeds={feeds}
              loading={scanLoading}
              error={scanError}
              onRefreshScan={(refreshFeeds) => void runScan(refreshFeeds)}
              onPrepareToolInSetup={(toolId) => void handlePrepareToolInSetup(toolId)}
            />
          )}

          {activeTab === 'check' && (
            <ProjectCheckView
              defaultProjectPath={defaultProjectPath}
              report={projectReport}
              plan={activePlan}
              checking={checkLoading}
              error={checkError}
              dependencyReport={dependencyReport}
              dependencyPlan={dependencyPlan}
              dependencyLoading={dependencyLoading}
              dependencyError={dependencyError}
              onRunCheck={handleRunProjectCheck}
              onRefreshDependencies={runDependencyAnalysis}
              onExecuteDependencyAction={handleExecuteDependencyAction}
              onOpenInSetupAssistant={(plan) => {
                setActivePlan(plan);
                setActiveTab('setup');
              }}
            />
          )}

          {activeTab === 'setup' && (
            <SetupAssistantView
              catalogue={catalogue}
              activePlan={activePlan}
              profiles={profiles}
              activeProfileReport={profileReport}
              onSelectPlan={(plan) => setActivePlan(plan)}
              onRequestToolPlan={(toolId, opts) =>
                api.createToolInstallPlan(toolId, opts).then((r) => r.plan)
              }
              onCheckAvailability={(toolId, ver) =>
                api.checkPackageAvailability(toolId, ver)
              }
              onExecutePlanAction={handleExecutePlanAction}
              onCancelPlanAction={(planId, actionId) =>
                api.cancelPlanAction(planId, actionId).then(() => undefined)
              }
              onRetryPlanAction={(planId, actionId) =>
                api.retryPlanAction(planId, actionId).then((r) => r.plan)
              }
              onCheckProfile={handleCheckProfile}
              onSaveProfile={handleSaveProfile}
              onScanAfterExecution={() => void runScan(false)}
            />
          )}

          {activeTab === 'history' && (
            <HistoryExportView
              history={history}
              installations={installations}
              loading={historyLoading}
              onExportWinGet={() => api.exportWinGet()}
              onExportManifest={() => api.exportManifest()}
              onExportReport={(format) => api.exportReport(format)}
            />
          )}
        </main>
      </div>
    </div>
  );
}
