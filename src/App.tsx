import {useCallback, useEffect, useMemo, useState} from 'react';
import {
  FolderCheck,
  History,
  Layers,
  RefreshCw,
  Stethoscope,
} from 'lucide-react';
import type {
  DetectionResult,
  PathDiagnosticFinding,
  ProjectAnalysisReport,
  RemediationPlan,
  ToolDefinition,
} from './DevDoctor.Core/index.ts';
import type {
  ExecutionStreamEvent,
  ScanHistoryEntry,
  VersionFeedSnapshot,
} from './DevDoctor.Infrastructure/index.ts';
import {DevDoctorApiClient} from './api/devDoctorClient.ts';
import {HistoryExportView} from './components/HistoryExportView.tsx';
import {InventoryView} from './components/InventoryView.tsx';
import {ProjectCheckView} from './components/ProjectCheckView.tsx';

type ActiveTab = 'inventory' | 'check' | 'history';

export default function App() {
  const api = useMemo(() => new DevDoctorApiClient(), []);
  const [activeTab, setActiveTab] = useState<ActiveTab>('inventory');

  const [defaultProjectPath, setDefaultProjectPath] = useState('');
  const [catalogue, setCatalogue] = useState<ToolDefinition[]>([]);
  const [detections, setDetections] = useState<DetectionResult[]>([]);
  const [pathFindings, setPathFindings] = useState<PathDiagnosticFinding[]>([]);
  const [feeds, setFeeds] = useState<VersionFeedSnapshot | null>(null);
  const [scanLoading, setScanLoading] = useState(true);
  const [scanError, setScanError] = useState<string | null>(null);

  const [projectReport, setProjectReport] = useState<ProjectAnalysisReport | null>(null);
  const [projectPlan, setProjectPlan] = useState<RemediationPlan | null>(null);
  const [checkLoading, setCheckLoading] = useState(false);
  const [checkError, setCheckError] = useState<string | null>(null);

  const [history, setHistory] = useState<ScanHistoryEntry[]>([]);
  const [historyLoading, setHistoryLoading] = useState(false);

  const loadHistory = useCallback(async () => {
    setHistoryLoading(true);
    try {
      const res = await api.getHistory(25);
      setHistory(res.entries);
    } catch {
      // History errors surface silently without blocking primary scan.
    } finally {
      setHistoryLoading(false);
    }
  }, [api]);

  const runScan = useCallback(
    async (refreshFeeds = false) => {
      setScanLoading(true);
      setScanError(null);
      try {
        const res = await api.runScan(refreshFeeds);
        setDetections(res.detections);
        setPathFindings(res.pathFindings);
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
        const [health, cat] = await Promise.all([
          api.getHealth(),
          api.getCatalogue(),
        ]);
        if (!active) return;
        setDefaultProjectPath(health.defaultProjectPath ?? '');
        setCatalogue(cat.tools);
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

  const handleRunProjectCheck = async (folderPath: string) => {
    setCheckLoading(true);
    setCheckError(null);
    try {
      const res = await api.checkProject(folderPath);
      setProjectReport(res.report);
      setProjectPlan(res.plan);
      setDetections(res.detections);
      void loadHistory();
    } catch (err) {
      setCheckError(err instanceof Error ? err.message : 'Project check failed.');
    } finally {
      setCheckLoading(false);
    }
  };

  const handleRequestToolPlan = async (toolId: string) => {
    const res = await api.createToolInstallPlan(toolId);
    return res.plan;
  };

  const handleExecutePlanAction = async (
    planId: string,
    actionId: string,
    onEvent: (event: ExecutionStreamEvent) => void,
  ) => {
    await api.executePlanAction(planId, actionId, onEvent);
  };

  const navItems: ReadonlyArray<{
    id: ActiveTab;
    label: string;
    icon: typeof Layers;
  }> = [
    {id: 'inventory', label: 'Machine Inventory', icon: Layers},
    {id: 'check', label: 'Project Check', icon: FolderCheck},
    {id: 'history', label: 'History & Export', icon: History},
  ];

  const currentTitle =
    activeTab === 'inventory'
      ? 'Workstation / Machine Inventory'
      : activeTab === 'check'
        ? 'Workstation / Project Check'
        : 'Workstation / History & Export';

  return (
    <div className="min-h-screen bg-slate-50 text-slate-900 flex flex-col lg:flex-row">
      {/* Left Sidebar Navigation */}
      <aside className="w-full lg:w-64 bg-white border-b lg:border-b-0 lg:border-r border-slate-200 shrink-0 flex flex-col">
        <div className="px-5 py-4 border-b border-slate-200 flex items-center gap-2.5">
          <div className="w-8 h-8 rounded-md bg-emerald-600 text-white flex items-center justify-center shrink-0">
            <Stethoscope className="w-4 h-4" aria-hidden="true" />
          </div>
          <span className="text-base font-bold tracking-tight text-slate-900 whitespace-nowrap">
            Dev Doctor
          </span>
        </div>

        <nav className="p-3 flex lg:flex-col gap-1 overflow-x-auto">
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

      {/* Main Content Area */}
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
            <span>{scanLoading ? 'Scanning...' : 'Rescan Machine'}</span>
          </button>
        </header>

        <main className="flex-1 p-6 max-w-6xl w-full mx-auto">
          {activeTab === 'inventory' && (
            <InventoryView
              detections={detections}
              catalogue={catalogue}
              pathFindings={pathFindings}
              feeds={feeds}
              loading={scanLoading}
              error={scanError}
              onRefreshScan={(refreshFeeds) => void runScan(refreshFeeds)}
              onRequestToolPlan={handleRequestToolPlan}
              onExecutePlanAction={handleExecutePlanAction}
            />
          )}

          {activeTab === 'check' && (
            <ProjectCheckView
              defaultProjectPath={defaultProjectPath}
              report={projectReport}
              plan={projectPlan}
              checking={checkLoading}
              error={checkError}
              onRunCheck={handleRunProjectCheck}
              onExecutePlanAction={handleExecutePlanAction}
            />
          )}

          {activeTab === 'history' && (
            <HistoryExportView
              history={history}
              loading={historyLoading}
              onExportWinGet={() => api.exportWinGet()}
              onExportManifest={() => api.exportManifest()}
            />
          )}
        </main>
      </div>
    </div>
  );
}
