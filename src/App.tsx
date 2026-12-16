import {useCallback, useEffect, useMemo, useState} from 'react';
import {
  FolderCheck,
  History,
  Layers,
  RefreshCw,
  Stethoscope,
  Wrench,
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

type ActiveTab = 'inventory' | 'check' | 'setup' | 'history';

export default function App() {
  const api = useMemo(() => new DevDoctorApiClient(), []);
  const [activeTab, setActiveTab] = useState<ActiveTab>('inventory');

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
        void loadHistory();
      } catch (err) {
        setScanError(err instanceof Error ? err.message : 'Machine scan failed.');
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
        setDefaultProjectPath(healthRes.defaultProjectPath ?? '');
        setCatalogue(cat.tools);
        setProfiles(profRes.profiles);
      } catch (err) {
        if (!active) return;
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

  const navItems: ReadonlyArray<{
    id: ActiveTab;
    label: string;
    icon: typeof Layers;
  }> = [
    {id: 'inventory', label: 'System Overview', icon: Layers},
    {id: 'check', label: 'Project Doctor', icon: FolderCheck},
    {id: 'setup', label: 'Setup Assistant', icon: Wrench},
    {id: 'history', label: 'Reports & History', icon: History},
  ];

  const currentTitle =
    activeTab === 'inventory'
      ? 'Workstation / System Overview'
      : activeTab === 'check'
        ? 'Workstation / Project Doctor'
        : activeTab === 'setup'
          ? 'Workstation / Setup Assistant'
          : 'Workstation / Reports & History';

  return (
    <div className="min-h-screen bg-slate-50 text-slate-900 flex flex-col lg:flex-row">
      <aside className="w-full lg:w-64 bg-white border-b lg:border-b-0 lg:border-r border-slate-200 shrink-0 flex flex-col">
        <div className="px-5 py-4 border-b border-slate-200 flex items-center gap-2.5">
          <div className="w-8 h-8 rounded-md bg-emerald-600 text-white flex items-center justify-center shrink-0">
            <Stethoscope className="w-4 h-4" aria-hidden="true" />
          </div>
          <span className="text-base font-bold tracking-tight text-slate-900 whitespace-nowrap">
            Dev Doctor
          </span>
        </div>

        <nav className="p-3 flex lg:flex-col gap-1 overflow-x-auto" aria-label="Primary">
          {navItems.map((item) => {
            const Icon = item.icon;
            const isActive = activeTab === item.id;
            return (
              <button
                key={item.id}
                type="button"
                onClick={() => {
                  setActiveTab(item.id);
                  if (item.id === 'history') {
                    void loadHistory();
                  }
                }}
                aria-current={isActive ? 'page' : undefined}
                className={`flex items-center gap-2.5 px-3 py-2 text-sm font-medium rounded-md transition-colors whitespace-nowrap shrink-0 ${
                  isActive
                    ? 'bg-emerald-50 text-emerald-800'
                    : 'text-slate-600 hover:bg-slate-100 hover:text-slate-900'
                }`}
              >
                <Icon
                  className={`w-4 h-4 shrink-0 ${isActive ? 'text-emerald-600' : 'text-slate-400'}`}
                  aria-hidden="true"
                />
                <span>{item.label}</span>
              </button>
            );
          })}
        </nav>
      </aside>

      <div className="flex-1 min-w-0 flex flex-col">
        <header className="bg-white border-b border-slate-200 px-6 py-3.5 flex items-center justify-between gap-4">
          <div className="text-sm font-medium text-slate-700 truncate">
            {currentTitle}
          </div>
          <button
            type="button"
            onClick={() => runScan(false)}
            disabled={scanLoading}
            className="inline-flex items-center gap-1.5 px-3.5 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 disabled:opacity-50 whitespace-nowrap shrink-0"
          >
            <RefreshCw className={`w-3.5 h-3.5 ${scanLoading ? 'animate-spin' : ''}`} aria-hidden="true" />
            <span>{scanLoading ? 'Scanning...' : 'Quick Scan'}</span>
          </button>
        </header>

        <main className="flex-1 p-6 max-w-6xl w-full mx-auto">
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
