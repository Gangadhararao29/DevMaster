import {useState} from 'react';
import {FolderSearch, Play, ShieldCheck} from 'lucide-react';
import type {
  PlanAction,
  ProjectAnalysisReport,
  RemediationPlan,
} from '../DevDoctor.Core/index.ts';
import type {ExecutionStreamEvent} from '../DevDoctor.Infrastructure/index.ts';
import {StatusIndicator, type SemanticState} from './StatusIndicator.tsx';

interface ProjectCheckViewProps {
  readonly defaultProjectPath: string;
  readonly report: ProjectAnalysisReport | null;
  readonly plan: RemediationPlan | null;
  readonly checking: boolean;
  readonly error: string | null;
  readonly onRunCheck: (folderPath: string) => Promise<void>;
  readonly onExecutePlanAction: (
    planId: string,
    actionId: string,
    onEvent: (event: ExecutionStreamEvent) => void,
  ) => Promise<void>;
}

export function ProjectCheckView({
  defaultProjectPath,
  report,
  plan,
  checking,
  error,
  onRunCheck,
  onExecutePlanAction,
}: ProjectCheckViewProps) {
  const [folderInput, setFolderInput] = useState(defaultProjectPath);
  const [runningActionId, setRunningActionId] = useState<string | null>(null);
  const [logsByAction, setLogsByAction] = useState<Record<string, string[]>>({});
  const [statusByAction, setStatusByAction] = useState<
    Record<string, PlanAction['status']>
  >({});

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    if (!folderInput.trim()) return;
    void onRunCheck(folderInput.trim());
  };

  const handleExecute = async (action: PlanAction) => {
    if (!plan) return;
    setRunningActionId(action.actionId);
    setLogsByAction((prev) => ({...prev, [action.actionId]: []}));
    setStatusByAction((prev) => ({...prev, [action.actionId]: 'running'}));

    try {
      await onExecutePlanAction(plan.planId, action.actionId, (event) => {
        if (event.message) {
          setLogsByAction((prev) => ({
            ...prev,
            [action.actionId]: [...(prev[action.actionId] ?? []), event.message],
          }));
        }
        if (event.status) {
          setStatusByAction((prev) => ({...prev, [action.actionId]: event.status!}));
        }
      });
      await onRunCheck(folderInput.trim());
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Execution failed.';
      setLogsByAction((prev) => ({
        ...prev,
        [action.actionId]: [...(prev[action.actionId] ?? []), msg],
      }));
      setStatusByAction((prev) => ({...prev, [action.actionId]: 'failed'}));
    } finally {
      setRunningActionId(null);
    }
  };

  return (
    <div className="space-y-6">
      {/* Folder picker form */}
      <form
        onSubmit={handleSubmit}
        className="bg-white border border-slate-200 rounded-lg p-5 space-y-3"
      >
        <div className="flex items-center justify-between gap-4">
          <div>
            <h2 className="text-sm font-semibold text-slate-900">
              Project Compatibility Check
            </h2>
            <p className="text-xs text-slate-500 mt-0.5">
              Read-only inspection of global.json, .csproj, package.json, and .nvmrc. Project scripts are never executed.
            </p>
          </div>
          {defaultProjectPath && folderInput !== defaultProjectPath && (
            <button
              type="button"
              onClick={() => setFolderInput(defaultProjectPath)}
              className="text-xs font-medium text-emerald-700 hover:underline whitespace-nowrap"
            >
              Use Current Workspace
            </button>
          )}
        </div>

        <div className="flex flex-wrap items-center gap-3">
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
              className="w-full pl-9 pr-3 py-2 text-sm font-mono border border-slate-200 rounded-md focus:outline-none focus:border-emerald-600"
            />
          </div>
          <button
            type="submit"
            disabled={checking || !folderInput.trim()}
            className="inline-flex items-center gap-2 px-4 py-2 text-sm font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 disabled:opacity-50 whitespace-nowrap"
          >
            <Play className="w-3.5 h-3.5" aria-hidden="true" />
            <span>{checking ? 'Analyzing...' : 'Check Project'}</span>
          </button>
        </div>
      </form>

      {error && (
        <div className="bg-white border border-red-200 rounded-lg p-4 text-sm text-red-700">
          {error}
        </div>
      )}

      {!report && !checking && (
        <div className="bg-white border border-slate-200 rounded-lg p-8 text-center space-y-3">
          <div className="text-sm font-medium text-slate-900">
            Select a project folder to check tool compatibility
          </div>
          <p className="text-xs text-slate-500 max-w-md mx-auto">
            Dev Doctor compares manifest constraints against installed runtimes and prepares server-verified WinGet actions for any missing or mismatched dependencies.
          </p>
          {defaultProjectPath && (
            <button
              type="button"
              onClick={() => {
                setFolderInput(defaultProjectPath);
                void onRunCheck(defaultProjectPath);
              }}
              className="px-4 py-2 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700"
            >
              Check Current Folder
            </button>
          )}
        </div>
      )}

      {report && (
        <>
          {/* Summary header */}
          <div className="bg-white border border-slate-200 rounded-lg p-5 flex flex-wrap items-center justify-between gap-4">
            <div>
              <div className="flex items-center gap-3">
                <h3 className="text-base font-semibold text-slate-900">
                  {report.projectName}
                </h3>
                <StatusIndicator
                  state={report.ready ? 'satisfied' : 'mismatch'}
                  label={report.ready ? 'Ready to Run' : 'Action Required'}
                />
              </div>
              <div className="mt-1 flex flex-wrap items-center gap-2 text-xs text-slate-500 font-mono">
                <span>{report.projectPath}</span>
                <span aria-hidden="true">·</span>
                <span>
                  {report.detectedFiles.length > 0
                    ? report.detectedFiles.join(' · ')
                    : 'No manifest files detected'}
                </span>
              </div>
            </div>
            <div className="text-xs font-mono tabular-nums text-slate-600">
              {report.checks.filter((c) => c.status === 'satisfied').length} /{' '}
              {report.checks.length} checks satisfied
            </div>
          </div>

          {/* Requirement Table */}
          <div className="bg-white border border-slate-200 rounded-lg overflow-hidden">
            <div className="px-4 py-3 border-b border-slate-200">
              <h3 className="text-sm font-semibold text-slate-900">
                Requirement Matrix
              </h3>
            </div>
            <div className="overflow-x-auto">
              <table className="w-full text-left border-collapse">
                <thead>
                  <tr className="bg-slate-50 border-b border-slate-200 text-xs font-medium text-slate-500">
                    <th className="py-2.5 px-4">Tool</th>
                    <th className="py-2.5 px-4">Source Manifest</th>
                    <th className="py-2.5 px-4">Required</th>
                    <th className="py-2.5 px-4">Installed</th>
                    <th className="py-2.5 px-4">Status</th>
                    <th className="py-2.5 px-4">Details</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-200 text-sm">
                  {report.checks.length === 0 ? (
                    <tr>
                      <td colSpan={6} className="py-8 px-4 text-center text-slate-500">
                        No version requirements declared in global.json, .csproj, package.json, or .nvmrc.
                      </td>
                    </tr>
                  ) : (
                    report.checks.map((row) => (
                      <tr key={row.requirement.id} className="h-11 hover:bg-slate-50/70">
                        <td className="py-2.5 px-4 font-medium text-slate-900">
                          {row.requirement.displayName}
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
                    ))
                  )}
                </tbody>
              </table>
            </div>
          </div>

          {/* Remediation Plan */}
          {plan && plan.actions.length > 0 && (
            <div className="bg-white border border-slate-200 rounded-lg overflow-hidden">
              <div className="px-4 py-3 border-b border-slate-200 flex items-center justify-between">
                <div>
                  <h3 className="text-sm font-semibold text-slate-900">
                    Proposed Remediation Plan
                  </h3>
                  <p className="text-xs text-slate-500 mt-0.5">
                    Each action requires individual approval. Commands are built strictly from the built-in catalogue.
                  </p>
                </div>
                <span className="text-xs font-mono text-slate-500">{plan.planId}</span>
              </div>

              <div className="divide-y divide-slate-200">
                {plan.actions.map((action) => {
                  const effectiveStatus =
                    statusByAction[action.actionId] ?? action.status;
                  const logs = logsByAction[action.actionId] ?? action.logs;

                  return (
                    <div key={action.actionId} className="p-4 space-y-3">
                      <div className="flex flex-wrap items-start justify-between gap-4">
                        <div>
                          <div className="flex items-center gap-3">
                            <span className="text-sm font-semibold text-slate-900">
                              {action.displayName}
                            </span>
                            <StatusIndicator state={effectiveStatus as SemanticState} />
                          </div>
                          <div className="mt-1 flex flex-wrap items-center gap-2 text-xs text-slate-500">
                            <span>Package: <strong className="font-mono text-slate-800">{action.wingetPackageId}</strong></span>
                            <span aria-hidden="true">·</span>
                            <span>{action.targetDescription}</span>
                            <span aria-hidden="true">·</span>
                            <span>{action.reason}</span>
                          </div>
                        </div>

                        <button
                          type="button"
                          onClick={() => handleExecute(action)}
                          disabled={
                            runningActionId !== null || effectiveStatus === 'verified'
                          }
                          className="inline-flex items-center gap-1.5 px-3.5 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 disabled:opacity-50 whitespace-nowrap"
                        >
                          <ShieldCheck className="w-3.5 h-3.5" aria-hidden="true" />
                          <span>
                            {runningActionId === action.actionId
                              ? 'Running...'
                              : effectiveStatus === 'verified'
                                ? 'Verified'
                                : 'Approve & Run'}
                          </span>
                        </button>
                      </div>

                      <div className="bg-slate-50 border border-slate-200 rounded-md px-3 py-2 font-mono text-xs text-slate-800 overflow-x-auto">
                        {action.command.executable} {action.command.args.join(' ')}
                      </div>

                      {logs.length > 0 && (
                        <pre className="bg-slate-900 text-slate-100 rounded-md p-3 font-mono text-xs max-h-48 overflow-y-auto whitespace-pre-wrap">
                          {logs.join('\n')}
                        </pre>
                      )}
                    </div>
                  );
                })}
              </div>
            </div>
          )}
        </>
      )}
    </div>
  );
}
