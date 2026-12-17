import {Fragment, useMemo, useState} from 'react';
import {
  Check,
  ChevronDown,
  ChevronRight,
  Copy,
  Download,
  Eye,
  FileCode2,
  FileJson,
  FileText,
  GitCompare,
  History,
  Wrench,
  X,
} from 'lucide-react';
import type {
  InstallationHistoryEntry,
  ScanHistoryEntry,
} from '../DevDoctor.Infrastructure/index.ts';
import type {ExportFileResponse} from '../api/devDoctorClient.ts';
import {StatusIndicator, type SemanticState} from './StatusIndicator.tsx';
import {AlertBanner} from './ui/AlertBanner.tsx';
import {EmptyState} from './ui/EmptyState.tsx';
import {TableSkeleton} from './ui/LoadingSkeleton.tsx';
import {SectionHeader} from './ui/SectionHeader.tsx';
import {ToolIcon} from './ui/ToolIcon.tsx';

interface HistoryExportViewProps {
  readonly history: readonly ScanHistoryEntry[];
  readonly installations: readonly InstallationHistoryEntry[];
  readonly loading: boolean;
  readonly onExportWinGet: () => Promise<ExportFileResponse>;
  readonly onExportManifest: () => Promise<ExportFileResponse>;
  readonly onExportReport: (format: 'json' | 'markdown') => Promise<ExportFileResponse>;
}

type DiffKind = 'added' | 'removed' | 'updated' | 'unchanged';

interface ScanToolSnapshot {
  toolId: string;
  displayName: string;
  status: string;
  activeVersion: string | null;
}

interface ComparisonRow {
  toolId: string;
  displayName: string;
  before: string;
  after: string;
  kind: DiffKind;
}

function summarizeScanPayload(entry: ScanHistoryEntry): string[] {
  try {
    const parsed = JSON.parse(entry.payloadJson) as Record<string, unknown>;
    const lines: string[] = [];
    if (Array.isArray(parsed.detections)) {
      const detections = parsed.detections as ScanToolSnapshot[];
      const installed = detections.filter((d) => d.status === 'installed').length;
      const missing = detections.filter((d) => d.status === 'missing').length;
      lines.push(
        `Scanned ${detections.length} tools (${installed} installed, ${missing} missing)`,
      );
    }
    if (typeof parsed.projectPath === 'string') {
      lines.push(`Project path: ${parsed.projectPath}`);
    }
    if (Array.isArray(parsed.technologies) && parsed.technologies.length > 0) {
      lines.push(`Technologies: ${(parsed.technologies as string[]).join(', ')}`);
    }
    if (Array.isArray(parsed.checks)) {
      lines.push(`Checks evaluated: ${parsed.checks.length}`);
    }
    return lines;
  } catch {
    return [];
  }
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
  const [copiedPreview, setCopiedPreview] = useState(false);
  const [exportError, setExportError] = useState<string | null>(null);
  const [compareIds, setCompareIds] = useState<[string, string]>(['', '']);
  const [onlyShowChanges, setOnlyShowChanges] = useState(false);
  const [historyFilter, setHistoryFilter] = useState<
    'all' | 'machine-scan' | 'project-check' | 'profile-check'
  >('all');
  const [expandedHistoryIds, setExpandedHistoryIds] = useState<Record<string, boolean>>({});

  const machineScans = useMemo(
    () => history.filter((h) => h.kind === 'machine-scan'),
    [history],
  );

  const filteredHistory = useMemo(
    () =>
      historyFilter === 'all'
        ? history
        : history.filter((entry) => entry.kind === historyFilter),
    [history, historyFilter],
  );

  const comparison = useMemo(() => {
    const [leftId, rightId] = compareIds;
    const left = machineScans.find((h) => h.id === leftId);
    const right = machineScans.find((h) => h.id === rightId);
    if (!left || !right) return null;

    try {
      const leftPayload = JSON.parse(left.payloadJson) as {
        detections?: ScanToolSnapshot[];
      };
      const rightPayload = JSON.parse(right.payloadJson) as {
        detections?: ScanToolSnapshot[];
      };
      const leftList = leftPayload.detections ?? [];
      const rightList = rightPayload.detections ?? [];

      const leftMap = new Map(leftList.map((item) => [item.toolId, item]));
      const rightMap = new Map(rightList.map((item) => [item.toolId, item]));
      const allToolIds = Array.from(new Set([...leftMap.keys(), ...rightMap.keys()]));

      const kindOrder: Record<DiffKind, number> = {
        added: 0,
        removed: 1,
        updated: 2,
        unchanged: 3,
      };

      const rows: ComparisonRow[] = allToolIds.map((toolId) => {
        const beforeItem = leftMap.get(toolId);
        const afterItem = rightMap.get(toolId);
        const displayName =
          afterItem?.displayName ?? beforeItem?.displayName ?? toolId;

        if (!beforeItem && afterItem) {
          return {
            toolId,
            displayName,
            before: 'Not present',
            after: `${afterItem.status} (${afterItem.activeVersion ?? '—'})`,
            kind: 'added',
          };
        }

        if (beforeItem && !afterItem) {
          return {
            toolId,
            displayName,
            before: `${beforeItem.status} (${beforeItem.activeVersion ?? '—'})`,
            after: 'Not present',
            kind: 'removed',
          };
        }

        const leftItem = beforeItem!;
        const rightItem = afterItem!;
        const changed =
          leftItem.status !== rightItem.status ||
          leftItem.activeVersion !== rightItem.activeVersion;

        return {
          toolId,
          displayName,
          before: `${leftItem.status} (${leftItem.activeVersion ?? '—'})`,
          after: `${rightItem.status} (${rightItem.activeVersion ?? '—'})`,
          kind: changed ? 'updated' : 'unchanged',
        };
      });

      rows.sort(
        (a, b) =>
          kindOrder[a.kind] - kindOrder[b.kind] ||
          a.displayName.localeCompare(b.displayName),
      );

      return {
        rows,
        counts: {
          added: rows.filter((r) => r.kind === 'added').length,
          removed: rows.filter((r) => r.kind === 'removed').length,
          updated: rows.filter((r) => r.kind === 'updated').length,
          unchanged: rows.filter((r) => r.kind === 'unchanged').length,
        },
      };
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
      setCopiedPreview(false);
      if (shouldDownload) {
        downloadFile(file);
      }
    } catch (err) {
      setExportError(err instanceof Error ? err.message : 'Export failed.');
    }
  };

  const copyPreviewContent = async () => {
    if (!preview) return;
    try {
      await navigator.clipboard.writeText(preview.content);
      setCopiedPreview(true);
      setTimeout(() => setCopiedPreview(false), 1800);
    } catch {
      // Clipboard may be unavailable
    }
  };

  return (
    <div className="space-y-5">
      {/* Export Cards */}
      <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
        <section className="bg-white border border-slate-200/90 rounded-lg p-5 flex flex-col justify-between gap-4 shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
          <div className="flex items-start gap-3">
            <span className="w-9 h-9 rounded-md bg-emerald-50 border border-emerald-200/70 text-emerald-700 flex items-center justify-center shrink-0">
              <FileText className="w-4 h-4" aria-hidden="true" />
            </span>
            <div>
              <h2 className="text-sm font-semibold text-slate-900">
                Diagnostic Environment Reports
              </h2>
              <p className="mt-1 text-xs text-slate-500 leading-relaxed">
                Export full machine inventory, operational health checks, project validation, and dependency audits as structured JSON or Markdown.
              </p>
            </div>
          </div>

          <div className="flex flex-wrap items-center gap-2 pt-1 border-t border-slate-100">
            <button
              type="button"
              onClick={() => handleExport('report-json', false)}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded-md hover:bg-slate-50 transition-colors whitespace-nowrap"
            >
              <Eye className="w-3.5 h-3.5 text-slate-400" aria-hidden="true" />
              <span>Preview JSON</span>
            </button>
            <button
              type="button"
              onClick={() => handleExport('report-json', true)}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 transition-colors whitespace-nowrap"
            >
              <Download className="w-3.5 h-3.5" aria-hidden="true" />
              <span>Report .json</span>
            </button>
            <button
              type="button"
              onClick={() => handleExport('report-md', false)}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded-md hover:bg-slate-50 transition-colors whitespace-nowrap"
            >
              <Eye className="w-3.5 h-3.5 text-slate-400" aria-hidden="true" />
              <span>Preview MD</span>
            </button>
            <button
              type="button"
              onClick={() => handleExport('report-md', true)}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 transition-colors whitespace-nowrap"
            >
              <Download className="w-3.5 h-3.5" aria-hidden="true" />
              <span>Report .md</span>
            </button>
          </div>
        </section>

        <section className="bg-white border border-slate-200/90 rounded-lg p-5 flex flex-col justify-between gap-4 shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
          <div className="flex items-start gap-3">
            <span className="w-9 h-9 rounded-md bg-teal-50 border border-teal-200/70 text-teal-700 flex items-center justify-center shrink-0">
              <FileCode2 className="w-4 h-4" aria-hidden="true" />
            </span>
            <div>
              <h2 className="text-sm font-semibold text-slate-900">
                WinGet DSC &amp; Team Manifest
              </h2>
              <p className="mt-1 text-xs text-slate-500 leading-relaxed">
                Generate declarative WinGet DSC configuration (.dsc.yaml) or a portable workstation team manifest (.json) for onboarding.
              </p>
            </div>
          </div>

          <div className="flex flex-wrap items-center gap-2 pt-1 border-t border-slate-100">
            <button
              type="button"
              onClick={() => handleExport('winget', false)}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded-md hover:bg-slate-50 transition-colors whitespace-nowrap"
            >
              <Eye className="w-3.5 h-3.5 text-slate-400" aria-hidden="true" />
              <span>Preview DSC</span>
            </button>
            <button
              type="button"
              onClick={() => handleExport('winget', true)}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 transition-colors whitespace-nowrap"
            >
              <Download className="w-3.5 h-3.5" aria-hidden="true" />
              <span>.dsc.yaml</span>
            </button>
            <button
              type="button"
              onClick={() => handleExport('manifest', false)}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded-md hover:bg-slate-50 transition-colors whitespace-nowrap"
            >
              <Eye className="w-3.5 h-3.5 text-slate-400" aria-hidden="true" />
              <span>Preview Manifest</span>
            </button>
            <button
              type="button"
              onClick={() => handleExport('manifest', true)}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 transition-colors whitespace-nowrap"
            >
              <FileJson className="w-3.5 h-3.5" aria-hidden="true" />
              <span>Manifest .json</span>
            </button>
          </div>
        </section>
      </div>

      {exportError && (
        <AlertBanner tone="error" title="Export Failed">
          {exportError}
        </AlertBanner>
      )}

      {preview && (
        <section className="bg-white border border-slate-200/90 rounded-lg overflow-hidden shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
          <div className="px-4 py-2.5 border-b border-slate-200/80 flex items-center justify-between gap-3 text-xs bg-slate-50/70">
            <span className="font-mono font-semibold text-slate-800">{preview.filename}</span>
            <div className="flex items-center gap-2">
              <button
                type="button"
                onClick={() => void copyPreviewContent()}
                className="inline-flex items-center gap-1 px-2.5 py-1 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded hover:bg-slate-50"
              >
                {copiedPreview ? (
                  <>
                    <Check className="w-3 h-3 text-emerald-600" aria-hidden="true" />
                    <span>Copied</span>
                  </>
                ) : (
                  <>
                    <Copy className="w-3 h-3" aria-hidden="true" />
                    <span>Copy</span>
                  </>
                )}
              </button>
              <button
                type="button"
                onClick={() => downloadFile(preview)}
                className="inline-flex items-center gap-1 px-2.5 py-1 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded hover:bg-slate-50"
              >
                <Download className="w-3 h-3" aria-hidden="true" />
                <span>Download</span>
              </button>
              <button
                type="button"
                onClick={() => setPreview(null)}
                aria-label="Close preview"
                className="p-1 text-slate-400 hover:text-slate-700 rounded"
              >
                <X className="w-4 h-4" aria-hidden="true" />
              </button>
            </div>
          </div>
          <pre className="p-4 bg-[#12141a] text-slate-100 font-mono text-xs overflow-x-auto max-h-72 leading-relaxed">
            {preview.content}
          </pre>
        </section>
      )}

      {/* Historical Scan Comparison */}
      {machineScans.length >= 2 && (
        <section className="bg-white border border-slate-200/90 rounded-lg overflow-hidden shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
          <SectionHeader
            title="Historical Scan Comparison"
            subtitle="Compare tools added, removed, updated, or unchanged between two workstation snapshots"
            actions={
              <div className="flex flex-wrap items-center gap-2 text-xs">
                <GitCompare className="w-3.5 h-3.5 text-emerald-600 shrink-0" aria-hidden="true" />
                <select
                  aria-label="Baseline scan"
                  value={compareIds[0]}
                  onChange={(e) => setCompareIds([e.target.value, compareIds[1]])}
                  className="px-2.5 py-1 border border-slate-200 rounded-md bg-white font-mono text-xs focus:outline-none focus:border-emerald-600 max-w-[230px]"
                >
                  <option value="">Baseline scan...</option>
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
                  className="px-2.5 py-1 border border-slate-200 rounded-md bg-white font-mono text-xs focus:outline-none focus:border-emerald-600 max-w-[230px]"
                >
                  <option value="">Target scan...</option>
                  {machineScans.map((s) => (
                    <option key={s.id} value={s.id}>
                      {new Date(s.scannedAt).toLocaleString()} — {s.summary}
                    </option>
                  ))}
                </select>
                <button
                  type="button"
                  onClick={() => setCompareIds([machineScans[1].id, machineScans[0].id])}
                  className="px-2.5 py-1 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded-md hover:bg-slate-50 transition-colors whitespace-nowrap"
                >
                  Latest 2
                </button>
              </div>
            }
          />

          {comparison ? (
            <div>
              <div className="px-4 py-2.5 bg-slate-50/70 border-b border-slate-200/70 flex flex-wrap items-center justify-between gap-3 text-xs">
                <div className="flex flex-wrap items-center gap-4 font-mono tabular-nums">
                  <span className="text-emerald-700 font-semibold">
                    +{comparison.counts.added} added
                  </span>
                  <span className="text-red-700 font-semibold">
                    -{comparison.counts.removed} removed
                  </span>
                  <span className="text-amber-700 font-semibold">
                    ~{comparison.counts.updated} updated
                  </span>
                  <span className="text-slate-500">
                    {comparison.counts.unchanged} unchanged
                  </span>
                </div>

                <label className="inline-flex items-center gap-2 text-xs text-slate-700 select-none">
                  <input
                    type="checkbox"
                    checked={onlyShowChanges}
                    onChange={(e) => setOnlyShowChanges(e.target.checked)}
                    className="rounded border-slate-300 text-emerald-600 focus:ring-emerald-600"
                  />
                  <span>Show changes only</span>
                </label>
              </div>

              <div className="overflow-x-auto">
                <table className="w-full text-left border-collapse text-xs">
                  <thead>
                    <tr className="bg-slate-50/80 border-b border-slate-200/80 text-[11px] font-semibold uppercase tracking-wider text-slate-500">
                      <th scope="col" className="py-2.5 px-4">Tool</th>
                      <th scope="col" className="py-2.5 px-4">Baseline</th>
                      <th scope="col" className="py-2.5 px-4">Comparison</th>
                      <th scope="col" className="py-2.5 px-4 text-right whitespace-nowrap">Diff</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-200/70 font-mono">
                    {comparison.rows
                      .filter((r) => !onlyShowChanges || r.kind !== 'unchanged')
                      .map((row) => {
                        const rowTint =
                          row.kind === 'added'
                            ? 'bg-emerald-50/35'
                            : row.kind === 'removed'
                              ? 'bg-red-50/35'
                              : row.kind === 'updated'
                                ? 'bg-amber-50/45'
                                : 'hover:bg-slate-50/70';

                        return (
                          <tr key={row.toolId} className={rowTint}>
                            <td className="py-2.5 px-4 font-sans font-semibold text-slate-900">
                              <div className="flex items-center gap-2">
                                <ToolIcon toolId={row.toolId} />
                                <span>{row.displayName}</span>
                              </div>
                            </td>
                            <td className="py-2.5 px-4 text-slate-600">{row.before}</td>
                            <td className="py-2.5 px-4 text-slate-900">{row.after}</td>
                            <td className="py-2.5 px-4 text-right font-sans whitespace-nowrap">
                              {row.kind === 'added' ? (
                                <StatusIndicator state="installed" label="Added" />
                              ) : row.kind === 'removed' ? (
                                <StatusIndicator state="missing" label="Removed" />
                              ) : row.kind === 'updated' ? (
                                <StatusIndicator state="warning" label="Updated" />
                              ) : (
                                <span className="text-slate-400">Unchanged</span>
                              )}
                            </td>
                          </tr>
                        );
                      })}
                    {onlyShowChanges &&
                      comparison.rows.every((r) => r.kind === 'unchanged') && (
                        <tr>
                          <td
                            colSpan={4}
                            className="py-6 px-4 text-center font-sans text-xs text-slate-500"
                          >
                            No tool status or version differences detected between the selected scans.
                          </td>
                        </tr>
                      )}
                  </tbody>
                </table>
              </div>
            </div>
          ) : (
            <div className="px-4 py-6 text-center text-xs text-slate-500">
              Choose a baseline and comparison scan above—or click <strong className="font-medium text-slate-700">Latest 2</strong>—to inspect added, removed, updated, and unchanged tools.
            </div>
          )}
        </section>
      )}

      {/* Installation & Remediation History */}
      <section className="bg-white border border-slate-200/90 rounded-lg overflow-hidden shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
        <SectionHeader
          title="Installation & Remediation History"
          subtitle="Executed tool installations, upgrades, and dependency updates"
          actions={
            <span className="text-xs font-mono tabular-nums text-slate-500">
              {installations.length} actions
            </span>
          }
        />

        {installations.length === 0 ? (
          <div className="p-6">
            <EmptyState
              icon={<Wrench className="w-5 h-5" aria-hidden="true" />}
              title="No remediation actions recorded yet"
              description="Approved actions executed in Setup Assistant or Project Doctor appear here with verification outcomes."
            />
          </div>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full text-left border-collapse">
              <thead>
                <tr className="bg-slate-50/80 border-b border-slate-200/80 text-[11px] font-semibold uppercase tracking-wider text-slate-500">
                  <th scope="col" className="py-2.5 px-4 whitespace-nowrap">Timestamp</th>
                  <th scope="col" className="py-2.5 px-4 whitespace-nowrap">Tool</th>
                  <th scope="col" className="py-2.5 px-4 whitespace-nowrap">Package</th>
                  <th scope="col" className="py-2.5 px-4 whitespace-nowrap">Target</th>
                  <th scope="col" className="py-2.5 px-4 whitespace-nowrap">Status</th>
                  <th scope="col" className="py-2.5 px-4">Summary</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-200/70 text-sm">
                {installations.map((inst) => (
                  <tr key={inst.id} className="hover:bg-slate-50/80 transition-colors">
                    <td className="py-2.5 px-4 font-mono tabular-nums text-xs text-slate-600 whitespace-nowrap">
                      {new Date(inst.executedAt).toLocaleString()}
                    </td>
                    <td className="py-2.5 px-4 whitespace-nowrap">
                      <div className="flex items-center gap-2">
                        <ToolIcon toolId={inst.toolId} />
                        <span className="text-xs font-semibold text-slate-900">
                          {inst.toolId}
                        </span>
                      </div>
                    </td>
                    <td className="py-2.5 px-4 font-mono text-xs text-slate-600 whitespace-nowrap">
                      {inst.packageId}
                    </td>
                    <td className="py-2.5 px-4 font-mono tabular-nums text-xs text-slate-700 whitespace-nowrap">
                      {inst.targetVersion}
                    </td>
                    <td className="py-2.5 px-4 whitespace-nowrap">
                      <StatusIndicator
                        state={
                          inst.status === 'inconclusive'
                            ? 'warning'
                            : (inst.status as SemanticState)
                        }
                        label={inst.status === 'inconclusive' ? 'Inconclusive' : undefined}
                      />
                    </td>
                    <td className="py-2.5 px-4 text-xs text-slate-600 leading-relaxed min-w-[220px]">
                      {inst.summary}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      {/* Local Scan & Check History */}
      {loading && history.length === 0 ? (
        <TableSkeleton rows={4} columns={5} message="Loading scan history..." />
      ) : (
        <section className="bg-white border border-slate-200/90 rounded-lg overflow-hidden shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
          <SectionHeader
            title="Local Scan & Check History"
            subtitle="Persisted workstation scans, project inspections, and profile checks"
            actions={
              <div className="flex flex-wrap items-center gap-2.5">
                <select
                  aria-label="Filter history by check type"
                  value={historyFilter}
                  onChange={(e) =>
                    setHistoryFilter(
                      e.target.value as
                        | 'all'
                        | 'machine-scan'
                        | 'project-check'
                        | 'profile-check',
                    )
                  }
                  className="px-2.5 py-1 text-xs border border-slate-200 rounded-md bg-white text-slate-700 focus:outline-none focus:border-emerald-600"
                >
                  <option value="all">All Types ({history.length})</option>
                  <option value="machine-scan">Machine Scans</option>
                  <option value="project-check">Project Checks</option>
                  <option value="profile-check">Profile Checks</option>
                </select>
                <span className="text-xs font-mono tabular-nums text-slate-500">
                  {filteredHistory.length} records
                </span>
              </div>
            }
          />

          {filteredHistory.length === 0 ? (
            <div className="p-6">
              <EmptyState
                icon={<History className="w-5 h-5" aria-hidden="true" />}
                title="No matching scan records"
                description={
                  history.length === 0
                    ? 'Run a Quick Scan or Project Doctor check to populate local history.'
                    : 'No recorded entries match the selected scan type filter.'
                }
              />
            </div>
          ) : (
            <div className="overflow-x-auto">
              <table className="w-full text-left border-collapse">
                <thead>
                  <tr className="bg-slate-50/80 border-b border-slate-200/80 text-[11px] font-semibold uppercase tracking-wider text-slate-500">
                    <th scope="col" className="py-2.5 px-4 whitespace-nowrap">Timestamp</th>
                    <th scope="col" className="py-2.5 px-4 whitespace-nowrap">Type</th>
                    <th scope="col" className="py-2.5 px-4">Target</th>
                    <th scope="col" className="py-2.5 px-4">Summary</th>
                    <th scope="col" className="py-2.5 px-4 whitespace-nowrap">Result</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-200/70 text-sm">
                  {filteredHistory.map((entry) => {
                    const details = summarizeScanPayload(entry);
                    const isExpanded = Boolean(expandedHistoryIds[entry.id]);

                    return (
                      <Fragment key={entry.id}>
                        <tr className="hover:bg-slate-50/80 transition-colors">
                          <td className="py-2.5 px-4 font-mono tabular-nums text-xs text-slate-600 whitespace-nowrap">
                            <div className="flex items-center gap-1.5">
                              {details.length > 0 ? (
                                <button
                                  type="button"
                                  onClick={() =>
                                    setExpandedHistoryIds((prev) => ({
                                      ...prev,
                                      [entry.id]: !prev[entry.id],
                                    }))
                                  }
                                  aria-expanded={isExpanded}
                                  aria-label={`Toggle details for ${entry.kind} at ${new Date(
                                    entry.scannedAt,
                                  ).toLocaleString()}`}
                                  className="p-0.5 -ml-1 text-slate-400 hover:text-slate-700 rounded transition-colors"
                                >
                                  {isExpanded ? (
                                    <ChevronDown className="w-3.5 h-3.5" aria-hidden="true" />
                                  ) : (
                                    <ChevronRight className="w-3.5 h-3.5" aria-hidden="true" />
                                  )}
                                </button>
                              ) : (
                                <span className="w-4 inline-block shrink-0" />
                              )}
                              <span>{new Date(entry.scannedAt).toLocaleString()}</span>
                            </div>
                          </td>
                          <td className="py-2.5 px-4 text-xs font-medium text-slate-700 whitespace-nowrap">
                            {entry.kind === 'project-check'
                              ? 'Project Check'
                              : entry.kind === 'profile-check'
                                ? 'Profile Check'
                                : 'Machine Scan'}
                          </td>
                          <td
                            className="py-2.5 px-4 font-mono text-xs text-slate-700 max-w-xs truncate"
                            title={entry.projectName ?? 'Workstation'}
                          >
                            {entry.projectName ?? 'Workstation'}
                          </td>
                          <td className="py-2.5 px-4 text-xs text-slate-600 leading-relaxed">
                            {entry.summary}
                          </td>
                          <td className="py-2.5 px-4 whitespace-nowrap">
                            {entry.ready === null ? (
                              <StatusIndicator state="installed" label="Scanned" />
                            ) : entry.ready ? (
                              <StatusIndicator state="satisfied" label="Ready" />
                            ) : (
                              <StatusIndicator state="mismatch" label="Needs Fixes" />
                            )}
                          </td>
                        </tr>
                        {isExpanded && details.length > 0 && (
                          <tr className="bg-slate-50/70">
                            <td
                              colSpan={5}
                              className="px-10 py-2.5 text-xs text-slate-600 border-t border-slate-200/60"
                            >
                              <div className="flex flex-wrap gap-x-6 gap-y-1 font-mono text-[11px]">
                                {details.map((line, idx) => (
                                  <span key={idx}>{line}</span>
                                ))}
                              </div>
                            </td>
                          </tr>
                        )}
                      </Fragment>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )}
        </section>
      )}
    </div>
  );
}
