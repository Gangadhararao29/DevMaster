import {useState} from 'react';
import {Download, FileCode2, FileJson} from 'lucide-react';
import type {ScanHistoryEntry} from '../DevDoctor.Infrastructure/index.ts';
import type {ExportFileResponse} from '../api/devDoctorClient.ts';
import {StatusIndicator} from './StatusIndicator.tsx';

interface HistoryExportViewProps {
  readonly history: readonly ScanHistoryEntry[];
  readonly loading: boolean;
  readonly onExportWinGet: () => Promise<ExportFileResponse>;
  readonly onExportManifest: () => Promise<ExportFileResponse>;
}

export function HistoryExportView({
  history,
  loading,
  onExportWinGet,
  onExportManifest,
}: HistoryExportViewProps) {
  const [preview, setPreview] = useState<ExportFileResponse | null>(null);
  const [exportError, setExportError] = useState<string | null>(null);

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

  const handleExport = async (kind: 'winget' | 'manifest', shouldDownload: boolean) => {
    setExportError(null);
    try {
      const file =
        kind === 'winget' ? await onExportWinGet() : await onExportManifest();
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
              <FileCode2 className="w-4 h-4 text-emerald-600" aria-hidden="true" />
              <span>WinGet Configuration (DSC)</span>
            </div>
            <p className="mt-1 text-xs text-slate-500">
              Exports a declarative WinGet configuration file so teammates can provision matching tools with winget configure.
            </p>
          </div>
          <div className="flex items-center gap-2">
            <button
              type="button"
              onClick={() => handleExport('winget', false)}
              className="px-3 py-1.5 text-xs font-medium text-slate-700 border border-slate-200 rounded-md hover:bg-slate-50 whitespace-nowrap"
            >
              Preview YAML
            </button>
            <button
              type="button"
              onClick={() => handleExport('winget', true)}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 whitespace-nowrap"
            >
              <Download className="w-3.5 h-3.5" aria-hidden="true" />
              <span>Download .dsc.yaml</span>
            </button>
          </div>
        </div>

        <div className="bg-white border border-slate-200 rounded-lg p-5 flex flex-col justify-between gap-4">
          <div>
            <div className="flex items-center gap-2 text-sm font-semibold text-slate-900">
              <FileJson className="w-4 h-4 text-emerald-600" aria-hidden="true" />
              <span>Team Environment Manifest</span>
            </div>
            <p className="mt-1 text-xs text-slate-500">
              Exports detected versions, repository constraints, and WinGet package IDs as a portable JSON manifest.
            </p>
          </div>
          <div className="flex items-center gap-2">
            <button
              type="button"
              onClick={() => handleExport('manifest', false)}
              className="px-3 py-1.5 text-xs font-medium text-slate-700 border border-slate-200 rounded-md hover:bg-slate-50 whitespace-nowrap"
            >
              Preview JSON
            </button>
            <button
              type="button"
              onClick={() => handleExport('manifest', true)}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 whitespace-nowrap"
            >
              <Download className="w-3.5 h-3.5" aria-hidden="true" />
              <span>Download .json</span>
            </button>
          </div>
        </div>
      </div>

      {exportError && (
        <div className="bg-white border border-red-200 rounded-lg p-4 text-sm text-red-700">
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
                <th className="py-2.5 px-4">Project</th>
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
                      {entry.kind === 'project-check' ? 'Project Check' : 'Machine Scan'}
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
