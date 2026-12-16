import {Fragment, useEffect, useState} from 'react';
import {
  ChevronDown,
  ChevronRight,
  FolderSearch,
  Play,
  Wrench,
} from 'lucide-react';
import type {
  ProjectAnalysisReport,
  RemediationPlan,
} from '../DevDoctor.Core/index.ts';
import {StatusIndicator, type SemanticState} from './StatusIndicator.tsx';

interface ProjectCheckViewProps {
  readonly defaultProjectPath: string;
  readonly report: ProjectAnalysisReport | null;
  readonly plan: RemediationPlan | null;
  readonly checking: boolean;
  readonly error: string | null;
  readonly onRunCheck: (folderPath: string) => Promise<void>;
  readonly onOpenInSetupAssistant: (plan: RemediationPlan) => void;
}

export function ProjectCheckView({
  defaultProjectPath,
  report,
  plan,
  checking,
  error,
  onRunCheck,
  onOpenInSetupAssistant,
}: ProjectCheckViewProps) {
  const [folderInput, setFolderInput] = useState(defaultProjectPath);
  const [expandedRows, setExpandedRows] = useState<Record<string, boolean>>({});

  useEffect(() => {
    if (defaultProjectPath && !folderInput) {
      setFolderInput(defaultProjectPath);
    }
  }, [defaultProjectPath, folderInput]);

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    if (!folderInput.trim()) return;
    void onRunCheck(folderInput.trim());
  };

  const toggleRow = (id: string) => {
    setExpandedRows((prev) => ({...prev, [id]: !prev[id]}));
  };

  return (
    <div className="space-y-6">
      <form
        onSubmit={handleSubmit}
        className="bg-white border border-slate-200 rounded-lg p-5 space-y-3"
      >
        <div className="flex items-center justify-between gap-4">
          <div>
            <h2 className="text-sm font-semibold text-slate-900">
              Project Doctor
            </h2>
            <p className="text-xs text-slate-500 mt-0.5">
              Read-only analysis of .NET, JavaScript/TypeScript, Python, DevOps, and Java manifests. Project scripts are never executed.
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
        <div
          role="alert"
          className="bg-white border border-red-200 rounded-lg p-4 text-sm text-red-700"
        >
          {error}
        </div>
      )}

      {!report && !checking && (
        <div className="bg-white border border-slate-200 rounded-lg p-8 text-center space-y-3">
          <div className="text-sm font-medium text-slate-900">
            Select a project folder to inspect requirements
          </div>
          <p className="text-xs text-slate-500 max-w-md mx-auto">
            Project Doctor detects stack technologies, checks compatibility against installed runtimes, and prepares a safe remediation plan for missing or mismatched tools.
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
          <div className="bg-white border border-slate-200 rounded-lg p-5 flex flex-wrap items-center justify-between gap-4">
            <div className="space-y-1">
              <div className="flex items-center gap-3">
                <h3 className="text-base font-semibold text-slate-900">
                  {report.projectName}
                </h3>
                <StatusIndicator
                  state={report.ready ? 'satisfied' : 'mismatch'}
                  label={report.ready ? 'Ready to Run' : 'Action Required'}
                />
              </div>
              <div className="text-xs text-slate-600">
                Technologies:{' '}
                <span className="font-medium text-slate-900">
                  {report.technologies.length > 0
                    ? report.technologies.join(' · ')
                    : 'None detected'}
                </span>
              </div>
              <div className="text-xs text-slate-500 font-mono">
                {report.projectPath} ·{' '}
                {report.detectedFiles.length > 0
                  ? report.detectedFiles.join(', ')
                  : 'No manifest files detected'}
              </div>
            </div>

            <div className="flex items-center gap-4">
              <div className="text-xs font-mono tabular-nums text-slate-600">
                {report.checks.filter((c) => c.status === 'satisfied').length} /{' '}
                {report.checks.length} checks satisfied
              </div>
              {plan && plan.actions.length > 0 && (
                <button
                  type="button"
                  onClick={() => onOpenInSetupAssistant(plan)}
                  className="inline-flex items-center gap-1.5 px-3.5 py-2 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 whitespace-nowrap"
                >
                  <Wrench className="w-3.5 h-3.5" aria-hidden="true" />
                  <span>Open Remediation ({plan.actions.length})</span>
                </button>
              )}
            </div>
          </div>

          {report.warnings.length > 0 && (
            <div className="bg-white border border-amber-200 rounded-lg p-4 space-y-1">
              <div className="text-xs font-semibold text-amber-800">
                Analyzer Warnings
              </div>
              {report.warnings.map((w, idx) => (
                <div key={idx} className="text-xs text-amber-800">
                  {w}
                </div>
              ))}
            </div>
          )}

          <div className="bg-white border border-slate-200 rounded-lg overflow-hidden">
            <div className="px-4 py-3 border-b border-slate-200 flex items-center justify-between">
              <h3 className="text-sm font-semibold text-slate-900">
                Requirement Comparison Matrix
              </h3>
              <span className="text-xs text-slate-500">
                Click a row to expand explanation and resolution
              </span>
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
                    <th className="py-2.5 px-4">Summary</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-200 text-sm">
                  {report.checks.length === 0 ? (
                    <tr>
                      <td colSpan={6} className="py-8 px-4 text-center text-slate-500">
                        No version requirements declared in supported manifest files.
                      </td>
                    </tr>
                  ) : (
                    report.checks.map((row) => {
                      const isExpanded = Boolean(expandedRows[row.requirement.id]);
                      return (
                        <Fragment key={row.requirement.id}>
                          <tr className="h-11 hover:bg-slate-50/70">
                            <td className="py-2.5 px-4 font-medium text-slate-900">
                              <div className="flex items-center gap-2">
                                <button
                                  type="button"
                                  onClick={() => toggleRow(row.requirement.id)}
                                  aria-expanded={isExpanded}
                                  aria-label={`Explain requirement for ${row.requirement.displayName}`}
                                  className="p-0.5 text-slate-400 hover:text-slate-700"
                                >
                                  {isExpanded ? (
                                    <ChevronDown className="w-4 h-4" />
                                  ) : (
                                    <ChevronRight className="w-4 h-4" />
                                  )}
                                </button>
                                <span>{row.requirement.displayName}</span>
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
                            <tr className="bg-slate-50/70">
                              <td colSpan={6} className="px-11 py-3 text-xs space-y-1.5">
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
                                  <div className="text-emerald-800">
                                    <strong className="text-emerald-900">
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
          </div>
        </>
      )}
    </div>
  );
}
