import {useMemo, useState} from 'react';
import {Download, FileCode2, FileJson, FileText, GitCompare} from 'lucide-react';
import type {
  InstallationHistoryEntry,
  ScanHistoryEntry,
} from '../DevDoctor.Infrastructure/index.ts';
import type {ExportFileResponse} from '../api/devDoctorClient.ts';
import {StatusIndicator, type SemanticState} from './StatusIndicator.tsx';

interface HistoryExportViewProps {
  readonly history: readonly ScanHistoryEntry[];
  readonly installations: readonly InstallationHistoryEntry[];
  readonly loading: boolean;
  readonly onExportWinGet: () => Promise<ExportFileResponse>;
  readonly onExportManifest: () => Promise<ExportFileResponse>;
  readonly onExportReport: (format: 'json' | 'markdown') => Promise<ExportFileResponse>;
}

export function HistoryExportView({
  history,
  installations,
  loading,
  onExportWinGet,
  onExportManifest,
  onExportReport,
}: HistoryExportViewProps) {
  const [preview, setPreview] = useState<ExportFileResponse | null>(null);
  const [exportError, setExportError] = useState<string | null>(null);
  const [compareIds, setCompareIds] = useState<[string, string]>(['', '']);

  const machineScans = useMemo(
    () => history.filter((h) => h.kind === 'machine-scan'),
    [history],
  );

  const comparison = useMemo(() => {
    const [leftId, rightId] = compareIds;
    const left = machineScans.find((h) => h.id === leftId);
    const right = machineScans.find((h) => h.id === rightId);
    if (!left || !right) return null;

    try {
      const leftPayload = JSON.parse(left.payloadJson) as {
        detections?: Array<{toolId: string; displayName: string; status: string; activeVersion: string | null}>;
      };
      const rightPayload = JSON.parse(right.payloadJson) as {
        detections?: Array<{toolId: string; displayName: string; status: string; activeVersion: string | null}>;
      };
      const leftList = leftPayload.detections ?? [];
      const rightList = rightPayload.detections ?? [];
      return leftList.map((item) => {
        const match = rightList.find((r) => r.toolId === item.toolId);
        return {
          toolId: item.toolId,
          displayName: item.displayName,
          before: `${item.status} (${item.activeVersion ?? '—'})`,
          after: match ? `${match.status} (${match.activeVersion ?? '—'})` : '—',
          changed:
            item.status !== match?.status || item.activeVersion !== match?.activeVersion,
        };
      });
    } catch {
      return null;
    }
  }, [compareIds, machineScans]);

  const downloadFile = (file: ExportFileResponse) => {
    const blob = new Blob([file.content], {type: 'text/plain;charset=utf-8'});
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = file.filename;
    document.body.appendChild(link);
    link.click();
    link.remove();
    URL.revokeObjectURL(url);
  };

  const handleExport = async (
    kind: 'winget' | 'manifest' | 'report-json' | 'report-md',
    shouldDownload: boolean,
  ) => {
    setExportError(null);
    try {
      const file =
        kind === 'winget'
          ? await onExportWinGet()
          : kind === 'manifest'
            ? await onExportManifest()
            : kind === 'report-json'
              ? await onExportReport('json')
              : await onExportReport('markdown');
      setPreview(file);
      if (shouldDownload) {
        downloadFile(file);
      }
    } catch (err) {
      setExportError(err instanceof Error ? err.message : 'Export failed.');
    }
  };

  return (
    <div className="space-y-6">
      {/* Export Actions */}
      <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
        <div className="bg-white border border-slate-200 rounded-lg p-5 flex flex-col justify-between gap-4">
          <div>
            <div className="flex items-center gap-2 text-sm font-semibold text-slate-900">
              <FileText className="w-4 h-4 text-emerald-600" aria-hidden="true" />
              <span>Diagnostic Environment Reports</span>
            </div>
            <p className="mt-1 text-xs text-slate-500">
              Export full machine inventory, operational health, project checks, and profile validation in JSON or Markdown.
            </p>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <button
              type="button"
              onClick={() => handleExport('report-json', false)}
              className="px-3 py-1.5 text-xs font-medium text-slate-700 border border-slate-200 rounded-md hover:bg-slate-50 whitespace-nowrap"
            >
              Preview JSON
            </button>
            <button
              type="button"
              onClick={() => handleExport('report-json', true)}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 whitespace-nowrap"
            >
              <Download className="w-3.5 h-3.5" aria-hidden="true" />
              <span>Report .json</span>
            </button>
            <button
              type="button"
              onClick={() => handleExport('report-md', false)}
              className="px-3 py-1.5 text-xs font-medium text-slate-700 border border-slate-200 rounded-md hover:bg-slate-50 whitespace-nowrap"
            >
              Preview MD
            </button>
            <button
              type="button"
              onClick={() => handleExport('report-md', true)}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 whitespace-nowrap"
            >
              <Download className="w-3.5 h-3.5" aria-hidden="true" />
              <span>Report .md</span>
            </button>
          </div>
        </div>

        <div className="bg-white border border-slate-200 rounded-lg p-5 flex flex-col justify-between gap-4">
          <div>
            <div className="flex items-center gap-2 text-sm font-semibold text-slate-900">
              <FileCode2 className="w-4 h-4 text-emerald-600" aria-hidden="true" />
              <span>WinGet DSC & Team Manifest</span>
            </div>
            <p className="mt-1 text-xs text-slate-500">
              Export declarative WinGet configuration (.dsc.yaml) or a portable team environment manifest (.json).
            </p>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <button
              type="button"
              onClick={() => handleExport('winget', false)}
              className="px-3 py-1.5 text-xs font-medium text-slate-700 border border-slate-200 rounded-md hover:bg-slate-50 whitespace-nowrap"
            >
              Preview DSC
            </button>
            <button
              type="button"
              onClick={() => handleExport('winget', true)}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 whitespace-nowrap"
            >
              <Download className="w-3.5 h-3.5" aria-hidden="true" />
              <span>.dsc.yaml</span>
            </button>
            <button
              type="button"
              onClick={() => handleExport('manifest', false)}
              className="px-3 py-1.5 text-xs font-medium text-slate-700 border border-slate-200 rounded-md hover:bg-slate-50 whitespace-nowrap"
            >
              Preview Manifest
            </button>
            <button
              type="button"
              onClick={() => handleExport('manifest', true)}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 whitespace-nowrap"
            >
              <FileJson className="w-3.5 h-3.5" aria-hidden="true" />
              <span>Manifest .json</span>
            </button>
          </div>
        </div>
      </div>

      {exportError && (
        <div role="alert" className="bg-white border border-red-200 rounded-lg p-4 text-sm text-red-700">
          {exportError}
        </div>
      )}

      {preview && (
        <div className="bg-white border border-slate-200 rounded-lg overflow-hidden">
          <div className="px-4 py-2.5 border-b border-slate-200 flex items-center justify-between text-xs">
            <span className="font-mono font-medium text-slate-800">{preview.filename}</span>
            <button
              type="button"
              onClick={() => setPreview(null)}
              className="text-slate-500 hover:text-slate-800"
            >
              Close Preview
            </button>
          </div>
          <pre className="p-4 bg-slate-50 font-mono text-xs text-slate-800 overflow-x-auto max-h-64">
            {preview.content}
          </pre>
        </div>
      )}

      {/* Historical Scan Comparison */}
      {machineScans.length >= 2 && (
        <div className="bg-white border border-slate-200 rounded-lg p-4 space-y-3">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div className="flex items-center gap-2 text-sm font-semibold text-slate-900">
              <GitCompare className="w-4 h-4 text-emerald-600" aria-hidden="true" />
              <span>Historical Scan Comparison</span>
            </div>
            <div className="flex flex-wrap items-center gap-2 text-xs">
              <select
                aria-label="Baseline scan"
                value={compareIds[0]}
                onChange={(e) => setCompareIds([e.target.value, compareIds[1]])}
                className="px-2.5 py-1 border border-slate-200 rounded bg-white font-mono"
              >
                <option value="">Select baseline scan...</option>
                {machineScans.map((s) => (
                  <option key={s.id} value={s.id}>
                    {new Date(s.scannedAt).toLocaleString()} — {s.summary}
                  </option>
                ))}
              </select>
              <span className="text-slate-400">vs</span>
              <select
                aria-label="Comparison scan"
                value={compareIds[1]}
                onChange={(e) => setCompareIds([compareIds[0], e.target.value])}
                className="px-2.5 py-1 border border-slate-200 rounded bg-white font-mono"
              >
                <option value="">Select target scan...</option>
                {machineScans.map((s) => (
                  <option key={s.id} value={s.id}>
                    {new Date(s.scannedAt).toLocaleString()} — {s.summary}
                  </option>
                ))}
              </select>
            </div>
          </div>

          {comparison && (
            <div className="overflow-x-auto border border-slate-200 rounded">
              <table className="w-full text-left border-collapse text-xs">
                <thead>
                  <tr className="bg-slate-50 border-b border-slate-200 text-slate-500">
                    <th className="py-2 px-3">Tool</th>
                    <th className="py-2 px-3">Baseline</th>
                    <th className="py-2 px-3">Comparison</th>
                    <th className="py-2 px-3">Change</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-200 font-mono">
                  {comparison.map((row) => (
                    <tr key={row.toolId} className={row.changed ? 'bg-amber-50/50' : ''}>
                      <td className="py-1.5 px-3 font-sans font-medium text-slate-900">
                        {row.displayName}
                      </td>
                      <td className="py-1.5 px-3 text-slate-600">{row.before}</td>
                      <td className="py-1.5 px-3 text-slate-800">{row.after}</td>
                      <td className="py-1.5 px-3 font-sans">
                        {row.changed ? (
                          <span className="text-amber-700 font-medium">Changed</span>
                        ) : (
                          <span className="text-slate-400">Unchanged</span>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}

      {/* Installation History */}
      <div className="bg-white border border-slate-200 rounded-lg overflow-hidden">
        <div className="px-4 py-3 border-b border-slate-200 flex items-center justify-between">
          <h2 className="text-sm font-semibold text-slate-900">
            Installation & Remediation History
          </h2>
          <span className="text-xs font-mono tabular-nums text-slate-500">
            {installations.length} actions
          </span>
        </div>
        <div className="overflow-x-auto">
          <table className="w-full text-left border-collapse">
            <thead>
              <tr className="bg-slate-50 border-b border-slate-200 text-xs font-medium text-slate-500">
                <th className="py-2.5 px-4">Timestamp</th>
                <th className="py-2.5 px-4">Tool</th>
                <th className="py-2.5 px-4">Package</th>
                <th className="py-2.5 px-4">Target</th>
                <th className="py-2.5 px-4">Status</th>
                <th className="py-2.5 px-4">Summary</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-200 text-sm">
              {installations.length === 0 ? (
                <tr>
                  <td colSpan={6} className="py-6 px-4 text-center text-xs text-slate-500">
                    No installation actions recorded yet.
                  </td>
                </tr>
              ) : (
                installations.map((inst) => (
                  <tr key={inst.id} className="h-10 hover:bg-slate-50/70">
                    <td className="py-2 px-4 font-mono tabular-nums text-xs text-slate-600 whitespace-nowrap">
                      {new Date(inst.executedAt).toLocaleString()}
                    </td>
                    <td className="py-2 px-4 text-xs font-medium text-slate-900">
                      {inst.toolId}
                    </td>
                    <td className="py-2 px-4 font-mono text-xs text-slate-600">
                      {inst.packageId}
                    </td>
                    <td className="py-2 px-4 font-mono text-xs text-slate-600">
                      {inst.targetVersion}
                    </td>
                    <td className="py-2 px-4">
                      <StatusIndicator
                        state={
                          inst.status === 'inconclusive'
                            ? 'warning'
                            : (inst.status as SemanticState)
                        }
                        label={inst.status === 'inconclusive' ? 'Inconclusive' : undefined}
                      />
                    </td>
                    <td className="py-2 px-4 text-xs text-slate-600 max-w-xs truncate">
                      {inst.summary}
                    </td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
      </div>

      {/* SQLite Scan History */}
      <div className="bg-white border border-slate-200 rounded-lg overflow-hidden">
        <div className="px-4 py-3 border-b border-slate-200 flex items-center justify-between">
          <h2 className="text-sm font-semibold text-slate-900">
            Local Scan & Check History
          </h2>
          <span className="text-xs font-mono tabular-nums text-slate-500">
            {history.length} records
          </span>
        </div>

        <div className="overflow-x-auto">
          <table className="w-full text-left border-collapse">
            <thead>
              <tr className="bg-slate-50 border-b border-slate-200 text-xs font-medium text-slate-500">
                <th className="py-2.5 px-4">Timestamp</th>
                <th className="py-2.5 px-4">Type</th>
                <th className="py-2.5 px-4">Target</th>
                <th className="py-2.5 px-4">Summary</th>
                <th className="py-2.5 px-4">Result</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-200 text-sm">
              {loading && history.length === 0 ? (
                <tr>
                  <td colSpan={5} className="py-6 px-4 text-center text-slate-500">
                    Loading scan history...
                  </td>
                </tr>
              ) : history.length === 0 ? (
                <tr>
                  <td colSpan={5} className="py-8 px-4 text-center text-slate-500">
                    No scans recorded yet. Run a Machine Scan or Project Check to populate local history.
                  </td>
                </tr>
              ) : (
                history.map((entry) => (
                  <tr key={entry.id} className="h-10 hover:bg-slate-50/70">
                    <td className="py-2 px-4 font-mono tabular-nums text-xs text-slate-600 whitespace-nowrap">
                      {new Date(entry.scannedAt).toLocaleString()}
                    </td>
                    <td className="py-2 px-4 text-xs text-slate-700 whitespace-nowrap">
                      {entry.kind === 'project-check'
                        ? 'Project Check'
                        : entry.kind === 'profile-check'
                          ? 'Profile Check'
                          : 'Machine Scan'}
                    </td>
                    <td className="py-2 px-4 font-mono text-xs text-slate-700 max-w-xs truncate">
                      {entry.projectName ?? 'Workstation'}
                    </td>
                    <td className="py-2 px-4 text-xs text-slate-700">{entry.summary}</td>
                    <td className="py-2 px-4">
                      {entry.ready === null ? (
                        <StatusIndicator state="installed" label="Scanned" />
                      ) : entry.ready ? (
                        <StatusIndicator state="satisfied" label="Ready" />
                      ) : (
                        <StatusIndicator state="mismatch" label="Needs Fixes" />
                      )}
                    </td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
      </div>
    </div>
  );
}
