import {useMemo, useState} from 'react';
import {
  CheckCircle2,
  Clock,
  FileJson,
  Layers,
  Loader2,
  PackageCheck,
  RotateCcw,
  ShieldAlert,
  ShieldCheck,
  Square,
  Terminal,
  Wrench,
  XCircle,
} from 'lucide-react';
import type {
  DevelopmentProfile,
  PlanAction,
  ProfileValidationReport,
  RemediationPlan,
  ToolDefinition,
} from '../DevDoctor.Core/index.ts';
import type {
  ExecutionStreamEvent,
  PackageAvailabilityResult,
} from '../DevDoctor.Infrastructure/index.ts';
import {StatusIndicator, type SemanticState} from './StatusIndicator.tsx';
import {AlertBanner} from './ui/AlertBanner.tsx';
import {EmptyState} from './ui/EmptyState.tsx';
import {SectionHeader} from './ui/SectionHeader.tsx';
import {ToolIcon} from './ui/ToolIcon.tsx';

interface SetupAssistantViewProps {
  readonly catalogue: readonly ToolDefinition[];
  readonly activePlan: RemediationPlan | null;
  readonly profiles: readonly DevelopmentProfile[];
  readonly activeProfileReport: ProfileValidationReport | null;
  readonly onSelectPlan: (plan: RemediationPlan) => void;
  readonly onRequestToolPlan: (
    toolId: string,
    options?: {targetVersion?: string; actionKind?: 'install' | 'update'},
  ) => Promise<RemediationPlan>;
  readonly onCheckAvailability: (
    toolId: string,
    version?: string,
  ) => Promise<PackageAvailabilityResult>;
  readonly onExecutePlanAction: (
    planId: string,
    actionId: string,
    onEvent: (event: ExecutionStreamEvent) => void,
  ) => Promise<void>;
  readonly onCancelPlanAction: (planId: string, actionId: string) => Promise<void>;
  readonly onRetryPlanAction: (
    planId: string,
    actionId: string,
  ) => Promise<RemediationPlan>;
  readonly onCheckProfile: (profileId: string) => Promise<void>;
  readonly onSaveProfile: (profile: DevelopmentProfile) => Promise<void>;
  readonly onScanAfterExecution: () => void;
}

export function SetupAssistantView({
  catalogue,
  activePlan,
  profiles,
  activeProfileReport,
  onSelectPlan,
  onRequestToolPlan,
  onCheckAvailability,
  onExecutePlanAction,
  onCancelPlanAction,
  onRetryPlanAction,
  onCheckProfile,
  onSaveProfile,
  onScanAfterExecution,
}: SetupAssistantViewProps) {
  const [selectedToolId, setSelectedToolId] = useState(catalogue[0]?.id ?? 'nodejs');
  const [targetVersionInput, setTargetVersionInput] = useState('');
  const [availability, setAvailability] = useState<PackageAvailabilityResult | null>(null);
  const [checkingAvail, setCheckingAvail] = useState(false);

  const [runningActionId, setRunningActionId] = useState<string | null>(null);
  const [logsByAction, setLogsByAction] = useState<Record<string, string[]>>({});
  const [statusByAction, setStatusByAction] = useState<Record<string, PlanAction['status']>>({});
  const [actionError, setActionError] = useState<string | null>(null);

  const [selectedProfileId, setSelectedProfileId] = useState(
    profiles[0]?.id ?? 'dotnet-developer',
  );
  const [profileJsonEditor, setProfileJsonEditor] = useState('');
  const [editingProfile, setEditingProfile] = useState(false);
  const [profileError, setProfileError] = useState<string | null>(null);

  const selectedTool = useMemo(
    () => catalogue.find((t) => t.id === selectedToolId) ?? catalogue[0] ?? null,
    [catalogue, selectedToolId],
  );

  const lifecycleGroups = useMemo(() => {
    const actions = activePlan?.actions ?? [];
    const getStatus = (a: PlanAction) => statusByAction[a.actionId] ?? a.status;
    return {
      running: actions.filter((a) => getStatus(a) === 'running'),
      planned: actions.filter(
        (a) => getStatus(a) === 'pending-approval' && a.command.runner !== 'diagnostic',
      ),
      completed: actions.filter((a) => getStatus(a) === 'verified'),
      failed: actions.filter((a) => getStatus(a) === 'failed'),
      cancelled: actions.filter((a) => getStatus(a) === 'cancelled'),
      investigations: actions.filter(
        (a) =>
          getStatus(a) === 'investigation-required' ||
          (a.command.runner === 'diagnostic' && getStatus(a) === 'pending-approval'),
      ),
    };
  }, [activePlan, statusByAction]);

  const handlePreparePlan = async (actionKind: 'install' | 'update') => {
    setActionError(null);
    try {
      const plan = await onRequestToolPlan(selectedToolId, {
        targetVersion: targetVersionInput.trim() || undefined,
        actionKind,
      });
      onSelectPlan(plan);
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Failed to create plan.');
    }
  };

  const handleCheckAvail = async () => {
    setCheckingAvail(true);
    setActionError(null);
    try {
      const res = await onCheckAvailability(
        selectedToolId,
        targetVersionInput.trim() || undefined,
      );
      setAvailability(res);
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Availability check failed.');
    } finally {
      setCheckingAvail(false);
    }
  };

  const handleExecute = async (action: PlanAction) => {
    if (!activePlan) return;
    setRunningActionId(action.actionId);
    setActionError(null);
    setLogsByAction((prev) => ({...prev, [action.actionId]: []}));
    setStatusByAction((prev) => ({...prev, [action.actionId]: 'running'}));

    try {
      await onExecutePlanAction(activePlan.planId, action.actionId, (event) => {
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
      onScanAfterExecution();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Execution failed.';
      setActionError(msg);
      setStatusByAction((prev) => ({...prev, [action.actionId]: 'failed'}));
    } finally {
      setRunningActionId(null);
    }
  };

  const handleCancel = async (action: PlanAction) => {
    if (!activePlan) return;
    try {
      await onCancelPlanAction(activePlan.planId, action.actionId);
      setStatusByAction((prev) => ({...prev, [action.actionId]: 'cancelled'}));
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Failed to cancel action.');
    }
  };

  const handleRetry = async (action: PlanAction) => {
    if (!activePlan) return;
    setActionError(null);
    try {
      const updatedPlan = await onRetryPlanAction(activePlan.planId, action.actionId);
      setStatusByAction((prev) => {
        const next = {...prev};
        delete next[action.actionId];
        return next;
      });
      onSelectPlan(updatedPlan);
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Failed to retry action.');
    }
  };

  const openProfileEditor = () => {
    const selected = profiles.find((p) => p.id === selectedProfileId);
    if (!selected) return;
    setProfileJsonEditor(JSON.stringify(selected, null, 2));
    setEditingProfile(true);
    setProfileError(null);
  };

  const handleSaveProfileJson = async () => {
    setProfileError(null);
    try {
      const parsed = JSON.parse(profileJsonEditor) as DevelopmentProfile;
      await onSaveProfile(parsed);
      setEditingProfile(false);
    } catch (err) {
      setProfileError(err instanceof Error ? err.message : 'Invalid profile JSON.');
    }
  };

  const renderActionCard = (action: PlanAction) => {
    const effectiveStatus = statusByAction[action.actionId] ?? action.status;
    const logs = logsByAction[action.actionId] ?? action.logs;
    const isRunning = runningActionId === action.actionId || effectiveStatus === 'running';
    const isDiagnostic = action.command.runner === 'diagnostic';
    const canRetry = effectiveStatus === 'failed' || effectiveStatus === 'cancelled';

    const stateSurface =
      effectiveStatus === 'running'
        ? 'bg-sky-50/30'
        : effectiveStatus === 'verified'
          ? 'bg-emerald-50/25'
          : effectiveStatus === 'failed'
            ? 'bg-red-50/25'
            : effectiveStatus === 'cancelled'
              ? 'bg-slate-50/70'
              : 'bg-white';

    const showProgress =
      effectiveStatus === 'running' ||
      effectiveStatus === 'verified' ||
      effectiveStatus === 'failed' ||
      effectiveStatus === 'cancelled';

    const lastLogLine = logs.length > 0 ? logs[logs.length - 1] : null;

    return (
      <div key={action.actionId} className={`p-4 space-y-3 ${stateSurface}`}>
        <div className="flex flex-wrap items-start justify-between gap-4">
          <div className="flex items-start gap-3 min-w-0 flex-1">
            <ToolIcon toolId={action.toolId} />
            <div className="space-y-1 min-w-0">
              <div className="flex flex-wrap items-center gap-2">
                <span className="text-sm font-semibold text-slate-900">
                  {action.displayName}
                </span>
                <StatusIndicator state={effectiveStatus as SemanticState} />
                <span className="text-[11px] font-mono text-slate-500 uppercase">
                  {action.actionKind}
                </span>
                <span className="text-xs font-mono text-slate-600">
                  · Target: {action.targetVersion}
                </span>
                {action.requiresAdmin && (
                  <span className="inline-flex items-center gap-1 text-xs font-medium text-amber-800">
                    <ShieldAlert className="w-3.5 h-3.5 text-amber-600" aria-hidden="true" />
                    <span>May require elevation</span>
                  </span>
                )}
              </div>
              <div className="text-xs text-slate-600">
                Package:{' '}
                <strong className="font-mono text-slate-800">{action.wingetPackageId}</strong>{' '}
                · Source: <span className="font-mono">{action.installSource}</span> ·{' '}
                {action.reason}
              </div>
              <div className="text-xs text-slate-500">
                Verification: {action.verificationProcedure}
              </div>
            </div>
          </div>

          <div className="flex items-center gap-2 shrink-0">
            {isRunning ? (
              <button
                type="button"
                onClick={() => handleCancel(action)}
                className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-white bg-red-600 rounded-md hover:bg-red-700 transition-colors whitespace-nowrap"
              >
                <Square className="w-3 h-3" aria-hidden="true" />
                <span>Cancel</span>
              </button>
            ) : canRetry ? (
              <button
                type="button"
                onClick={() => handleRetry(action)}
                className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-slate-700 bg-white border border-slate-300 rounded-md hover:bg-slate-50 transition-colors whitespace-nowrap"
              >
                <RotateCcw className="w-3.5 h-3.5" aria-hidden="true" />
                <span>Prepare Retry</span>
              </button>
            ) : !isDiagnostic ? (
              <button
                type="button"
                onClick={() => handleExecute(action)}
                disabled={runningActionId !== null || effectiveStatus === 'verified'}
                className="inline-flex items-center gap-1.5 px-3.5 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 disabled:opacity-50 transition-colors whitespace-nowrap shadow-xs"
              >
                <ShieldCheck className="w-3.5 h-3.5" aria-hidden="true" />
                <span>
                  {effectiveStatus === 'verified' ? 'Completed' : 'Approve & Run'}
                </span>
              </button>
            ) : null}
          </div>
        </div>

        {showProgress && (
          <div
            className="flex flex-wrap items-center gap-x-4 gap-y-1.5 text-[11px] font-medium pt-0.5"
            aria-label="Action execution stages"
          >
            <span className="inline-flex items-center gap-1.5 text-emerald-700">
              <CheckCircle2 className="w-3.5 h-3.5 shrink-0" aria-hidden="true" />
              <span>1. Approved</span>
            </span>
            <span className="text-slate-300" aria-hidden="true">→</span>
            <span
              className={`inline-flex items-center gap-1.5 ${
                effectiveStatus === 'running'
                  ? 'text-sky-700'
                  : effectiveStatus === 'failed'
                    ? 'text-red-700'
                    : effectiveStatus === 'cancelled'
                      ? 'text-slate-500'
                      : 'text-emerald-700'
              }`}
            >
              {effectiveStatus === 'running' ? (
                <Loader2 className="w-3.5 h-3.5 animate-spin shrink-0" aria-hidden="true" />
              ) : effectiveStatus === 'failed' ? (
                <XCircle className="w-3.5 h-3.5 shrink-0" aria-hidden="true" />
              ) : effectiveStatus === 'cancelled' ? (
                <Square className="w-3 h-3 shrink-0" aria-hidden="true" />
              ) : (
                <CheckCircle2 className="w-3.5 h-3.5 shrink-0" aria-hidden="true" />
              )}
              <span>
                2.{' '}
                {effectiveStatus === 'running'
                  ? 'Running Command'
                  : effectiveStatus === 'failed'
                    ? 'Execution Failed'
                    : effectiveStatus === 'cancelled'
                      ? 'Cancelled'
                      : 'Executed'}
              </span>
            </span>
            <span className="text-slate-300" aria-hidden="true">→</span>
            <span
              className={`inline-flex items-center gap-1.5 ${
                effectiveStatus === 'verified'
                  ? 'text-emerald-700'
                  : effectiveStatus === 'failed'
                    ? 'text-red-700'
                    : 'text-slate-500'
              }`}
            >
              {effectiveStatus === 'verified' ? (
                <CheckCircle2 className="w-3.5 h-3.5 shrink-0" aria-hidden="true" />
              ) : (
                <Clock className="w-3.5 h-3.5 shrink-0" aria-hidden="true" />
              )}
              <span>
                3.{' '}
                {effectiveStatus === 'verified'
                  ? 'Verified & Rescanned'
                  : effectiveStatus === 'failed'
                    ? 'Verification Failed'
                    : effectiveStatus === 'cancelled'
                      ? 'Skipped'
                      : 'Awaiting Verification'}
              </span>
            </span>
          </div>
        )}

        <div className="bg-[#12141a] text-slate-100 rounded-md px-3.5 py-2.5 font-mono text-xs overflow-x-auto flex items-center gap-2">
          <Terminal className="w-3.5 h-3.5 text-emerald-400 shrink-0" aria-hidden="true" />
          <span>
            {action.command.executable} {action.command.args.join(' ')}
          </span>
        </div>

        {action.expectedChanges.length > 0 && (
          <ul className="text-xs text-slate-600 list-disc pl-5 space-y-0.5">
            {action.expectedChanges.map((change, idx) => (
              <li key={idx}>{change}</li>
            ))}
          </ul>
        )}

        {canRetry && (
          <div
            className={`rounded-md px-3 py-2 text-xs ${
              effectiveStatus === 'failed'
                ? 'bg-red-50/80 text-red-900'
                : 'bg-slate-100 text-slate-700'
            }`}
          >
            <span className="font-semibold">
              {effectiveStatus === 'failed' ? 'Action failed:' : 'Action cancelled:'}
            </span>{' '}
            {lastLogLine ?? 'No output recorded.'} Click{' '}
            <strong className="font-semibold">Prepare Retry</strong> to reset this step for re-execution.
          </div>
        )}

        {logs.length > 0 && (
          <div className="rounded-md overflow-hidden border border-slate-800 bg-[#0d0f14]">
            <div className="px-3 py-1.5 bg-[#161922] border-b border-slate-800 flex items-center justify-between text-[11px] font-mono text-slate-400">
              <span>Execution Output</span>
              <span className="tabular-nums">{logs.length} lines</span>
            </div>
            <pre className="text-slate-200 p-3 font-mono text-xs max-h-48 overflow-y-auto whitespace-pre-wrap leading-relaxed">
              {logs.join('\n')}
            </pre>
          </div>
        )}
      </div>
    );
  };

  const renderLifecycleSection = (
    title: string,
    icon: typeof Clock,
    actions: readonly PlanAction[],
    headerTint: string,
  ) => {
    if (actions.length === 0) return null;
    const Icon = icon;
    return (
      <div className="border-t border-slate-200/80 first:border-t-0">
        <div
          className={`px-4 py-2 text-xs font-semibold flex items-center justify-between gap-2 ${headerTint}`}
        >
          <span className="inline-flex items-center gap-2">
            <Icon className="w-3.5 h-3.5 shrink-0" aria-hidden="true" />
            <span>{title}</span>
          </span>
          <span className="font-mono tabular-nums text-[11px] opacity-80">
            {actions.length}
          </span>
        </div>
        <div className="divide-y divide-slate-200/80">
          {actions.map(renderActionCard)}
        </div>
      </div>
    );
  };

  return (
    <div className="space-y-5">
      {/* Top 2-column configuration grid on xl screens */}
      <div className="grid grid-cols-1 xl:grid-cols-2 gap-5">
        {/* Tool Browser & Version-Aware Installer */}
        <section className="bg-white border border-slate-200/90 rounded-lg overflow-hidden shadow-[0_1px_2px_rgba(15,23,42,0.03)] flex flex-col">
          <SectionHeader
            title="Version-Aware Tool Installer"
            subtitle="Browse catalogue tools, verify WinGet availability, and prepare a single-use plan"
          />

          <div className="p-4 space-y-4 flex-1 flex flex-col justify-between">
            <div className="space-y-3">
              <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
                <div className="sm:col-span-2">
                  <label
                    htmlFor="setup-tool-select"
                    className="block text-xs font-medium text-slate-700 mb-1"
                  >
                    Catalogue Tool
                  </label>
                  <select
                    id="setup-tool-select"
                    value={selectedToolId}
                    onChange={(e) => {
                      setSelectedToolId(e.target.value);
                      setAvailability(null);
                    }}
                    className="w-full px-3 py-2 text-xs border border-slate-200 rounded-md bg-white focus:outline-none focus:border-emerald-600"
                  >
                    {catalogue.map((t) => (
                      <option key={t.id} value={t.id}>
                        {t.displayName} ({t.wingetPackageId})
                      </option>
                    ))}
                  </select>
                </div>

                <div>
                  <label
                    htmlFor="setup-version-input"
                    className="block text-xs font-medium text-slate-700 mb-1"
                  >
                    Target Version
                  </label>
                  <input
                    id="setup-version-input"
                    type="text"
                    value={targetVersionInput}
                    onChange={(e) => setTargetVersionInput(e.target.value)}
                    placeholder="e.g. 22.14.0"
                    className="w-full px-3 py-2 text-xs font-mono border border-slate-200 rounded-md bg-slate-50/50 focus:bg-white focus:outline-none focus:border-emerald-600"
                  />
                </div>
              </div>

              {selectedTool && (
                <div className="flex items-start gap-3 bg-slate-50/90 rounded-md px-3.5 py-3 text-xs">
                  <ToolIcon toolId={selectedTool.id} />
                  <div className="min-w-0 flex-1 space-y-1">
                    <div className="flex flex-wrap items-center justify-between gap-2">
                      <span className="font-semibold text-slate-900">
                        {selectedTool.displayName}
                      </span>
                      <span className="font-mono text-[11px] text-slate-500">
                        {selectedTool.installStrategy === 'npm-global'
                          ? 'Strategy: npm-global'
                          : `WinGet: ${selectedTool.wingetPackageId}`}
                      </span>
                    </div>
                    <div className="font-mono text-[11px] text-slate-600 truncate">
                      Executables: {selectedTool.executables.join(', ')} · Detector:{' '}
                      {selectedTool.detectorKind}
                    </div>
                    <p className="text-[11px] text-slate-500 leading-relaxed">
                      Leave Target Version blank for the latest stable release, or enter a specific version before checking availability or preparing a plan.
                    </p>
                  </div>
                </div>
              )}

              {availability && (
                <AlertBanner
                  tone={availability.available ? 'success' : 'warning'}
                  title={availability.available ? 'Package Available' : 'Package Unavailable'}
                >
                  <span className="font-mono font-semibold">{availability.packageId}</span>:{' '}
                  {availability.message}
                </AlertBanner>
              )}
            </div>

            <div className="flex flex-wrap items-center justify-end gap-2 pt-1">
              <button
                type="button"
                onClick={handleCheckAvail}
                disabled={checkingAvail}
                className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded-md hover:bg-slate-50 disabled:opacity-50 transition-colors whitespace-nowrap"
              >
                <PackageCheck className="w-3.5 h-3.5" aria-hidden="true" />
                <span>{checkingAvail ? 'Checking...' : 'Check Availability'}</span>
              </button>

              <button
                type="button"
                onClick={() => handlePreparePlan('update')}
                className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded-md hover:bg-slate-50 transition-colors whitespace-nowrap"
              >
                <span>Prepare Update</span>
              </button>

              <button
                type="button"
                onClick={() => handlePreparePlan('install')}
                className="inline-flex items-center gap-1.5 px-3.5 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 transition-colors whitespace-nowrap shadow-xs"
              >
                <Wrench className="w-3.5 h-3.5" aria-hidden="true" />
                <span>Prepare Install Plan</span>
              </button>
            </div>
          </div>
        </section>

        {/* Development Profiles Section */}
        <section className="bg-white border border-slate-200/90 rounded-lg overflow-hidden shadow-[0_1px_2px_rgba(15,23,42,0.03)] flex flex-col">
          <SectionHeader
            title="Development Profiles"
            subtitle="Validate workstation readiness against role baselines or customize profile JSON"
          />

          <div className="p-4 space-y-4 flex-1">
            <div className="flex flex-wrap items-end gap-2.5">
              <div className="flex-1 min-w-[180px]">
                <label
                  htmlFor="setup-profile-select"
                  className="block text-xs font-medium text-slate-700 mb-1"
                >
                  Role Profile
                </label>
                <select
                  id="setup-profile-select"
                  aria-label="Select development profile"
                  value={selectedProfileId}
                  onChange={(e) => setSelectedProfileId(e.target.value)}
                  className="w-full px-3 py-2 text-xs border border-slate-200 rounded-md bg-white focus:outline-none focus:border-emerald-600"
                >
                  {profiles.map((p) => (
                    <option key={p.id} value={p.id}>
                      {p.name}
                    </option>
                  ))}
                </select>
              </div>

              <button
                type="button"
                onClick={() => void onCheckProfile(selectedProfileId)}
                className="inline-flex items-center gap-1.5 px-3.5 py-2 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 transition-colors whitespace-nowrap shadow-xs"
              >
                <Layers className="w-3.5 h-3.5" aria-hidden="true" />
                <span>Validate Profile</span>
              </button>

              <button
                type="button"
                onClick={openProfileEditor}
                className="inline-flex items-center gap-1.5 px-3 py-2 text-xs font-medium text-slate-700 bg-white border border-slate-200 rounded-md hover:bg-slate-50 transition-colors whitespace-nowrap"
              >
                <FileJson className="w-3.5 h-3.5" aria-hidden="true" />
                <span>Edit JSON</span>
              </button>
            </div>

            {profileError && (
              <AlertBanner tone="error">{profileError}</AlertBanner>
            )}

            {editingProfile && (
              <div className="space-y-2.5 border-t border-slate-200/80 pt-3">
                <textarea
                  value={profileJsonEditor}
                  onChange={(e) => setProfileJsonEditor(e.target.value)}
                  rows={8}
                  aria-label="Profile JSON definition"
                  className="w-full p-2.5 font-mono text-xs border border-slate-200 rounded bg-slate-50/50 focus:bg-white focus:outline-none focus:border-emerald-600"
                />
                <div className="flex items-center justify-end gap-2">
                  <button
                    type="button"
                    onClick={() => setEditingProfile(false)}
                    className="px-3 py-1.5 text-xs font-medium text-slate-600 border border-slate-200 rounded bg-white hover:bg-slate-50"
                  >
                    Cancel
                  </button>
                  <button
                    type="button"
                    onClick={() => void handleSaveProfileJson()}
                    className="px-3 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded hover:bg-emerald-700"
                  >
                    Save Profile
                  </button>
                </div>
              </div>
            )}

            {activeProfileReport ? (
              <div className="border-t border-slate-200/80 pt-3 space-y-2">
                <div className="flex items-center justify-between text-xs">
                  <span className="font-semibold text-slate-900">
                    {activeProfileReport.profile.name}{' '}
                    <span className="font-mono text-slate-500 font-normal">
                      ({activeProfileReport.requiredSatisfied}/
                      {activeProfileReport.requiredTotal} required)
                    </span>
                  </span>
                  <StatusIndicator
                    state={activeProfileReport.ready ? 'satisfied' : 'mismatch'}
                    label={activeProfileReport.ready ? 'Profile Ready' : 'Missing Requirements'}
                  />
                </div>
                <div className="divide-y divide-slate-200/70 max-h-56 overflow-y-auto">
                  {activeProfileReport.checks.map((c) => (
                    <div
                      key={c.rule.toolId}
                      className="py-2 flex flex-wrap items-center justify-between gap-2 text-xs"
                    >
                      <div className="flex items-center gap-2 min-w-0">
                        <StatusIndicator state={c.status as SemanticState} />
                        <span className="font-medium text-slate-900">{c.displayName}</span>
                        <span className="text-slate-500 font-mono text-[11px]">
                          {c.rule.required ? 'Required' : 'Optional'} · {c.rule.compatibleRange}
                        </span>
                      </div>
                      <span className="text-slate-600">{c.summary}</span>
                    </div>
                  ))}
                </div>
              </div>
            ) : (
              !editingProfile && (
                <div className="border-t border-slate-200/70 pt-4 text-xs text-slate-500 text-center">
                  Select a profile and click Validate Profile to compare required tools against your workstation.
                </div>
              )
            )}
          </div>
        </section>
      </div>

      {actionError && (
        <AlertBanner tone="error" title="Plan Execution Error">
          {actionError}
        </AlertBanner>
      )}

      {/* Active Remediation Plan with clear lifecycle state separation */}
      {!activePlan || activePlan.actions.length === 0 ? (
        <EmptyState
          icon={<CheckCircle2 className="w-5 h-5 text-emerald-600" aria-hidden="true" />}
          title="No pending setup actions"
          description="Prepare an installation or update above, run a Project Doctor check, or validate a Development Profile to review commands and approve execution."
        />
      ) : (
        <section className="bg-white border border-slate-200/90 rounded-lg overflow-hidden shadow-[0_1px_2px_rgba(15,23,42,0.03)]">
          <SectionHeader
            title="Active Remediation Plan"
            subtitle={`Review exact commands before approving · Single-use actions expire at ${new Date(
              activePlan.expiresAt,
            ).toLocaleTimeString()}`}
            actions={
              <div className="flex flex-wrap items-center gap-3 text-xs font-mono tabular-nums text-slate-500">
                <span>
                  {lifecycleGroups.planned.length} planned · {lifecycleGroups.running.length}{' '}
                  running · {lifecycleGroups.completed.length} completed ·{' '}
                  {lifecycleGroups.failed.length} failed · {lifecycleGroups.cancelled.length}{' '}
                  cancelled
                </span>
                <span className="text-slate-400">{activePlan.planId}</span>
              </div>
            }
          />

          <div>
            {renderLifecycleSection(
              'Running Actions',
              Loader2,
              lifecycleGroups.running,
              'bg-sky-50/80 text-sky-900 border-b border-sky-200/70',
            )}
            {renderLifecycleSection(
              'Planned Actions (Awaiting Approval)',
              Clock,
              lifecycleGroups.planned,
              'bg-slate-50 text-slate-700 border-b border-slate-200/80',
            )}
            {renderLifecycleSection(
              'Failed Actions',
              XCircle,
              lifecycleGroups.failed,
              'bg-red-50/80 text-red-900 border-b border-red-200/70',
            )}
            {renderLifecycleSection(
              'Cancelled Actions',
              Square,
              lifecycleGroups.cancelled,
              'bg-slate-100 text-slate-700 border-b border-slate-200/80',
            )}
            {renderLifecycleSection(
              'Completed & Verified Actions',
              CheckCircle2,
              lifecycleGroups.completed,
              'bg-emerald-50/80 text-emerald-900 border-b border-emerald-200/70',
            )}
            {renderLifecycleSection(
              'Investigation Required (Manual Verification)',
              ShieldAlert,
              lifecycleGroups.investigations,
              'bg-amber-50/80 text-amber-900 border-b border-amber-200/70',
            )}
          </div>
        </section>
      )}
    </div>
  );
}
