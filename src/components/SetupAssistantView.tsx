import {useMemo, useState} from 'react';
import {
  CheckCircle2,
  Layers,
  RotateCcw,
  ShieldAlert,
  ShieldCheck,
  Square,
  Wrench,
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

  const groupedActions = useMemo(() => {
    const actions = activePlan?.actions ?? [];
    return {
      installs: actions.filter((a) => a.actionKind === 'install'),
      updates: actions.filter((a) => a.actionKind === 'update' || a.actionKind === 'repair'),
      investigations: actions.filter((a) => a.actionKind === 'investigate'),
    };
  }, [activePlan]);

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
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Failed to cancel action.');
    }
  };

  const handleRetry = async (action: PlanAction) => {
    if (!activePlan) return;
    setActionError(null);
    try {
      const updatedPlan = await onRetryPlanAction(activePlan.planId, action.actionId);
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
    const isRunning = runningActionId === action.actionId;
    const isDiagnostic = action.command.runner === 'diagnostic';
    const canRetry = effectiveStatus === 'failed' || effectiveStatus === 'cancelled';

    return (
      <div key={action.actionId} className="p-4 space-y-3">
        <div className="flex flex-wrap items-start justify-between gap-4">
          <div className="space-y-1">
            <div className="flex flex-wrap items-center gap-2.5">
              <span className="text-sm font-semibold text-slate-900">
                {action.displayName}
              </span>
              <StatusIndicator state={effectiveStatus as SemanticState} />
              <span className="text-xs font-mono text-slate-500">
                Target: {action.targetVersion}
              </span>
              {action.requiresAdmin && (
                <span className="inline-flex items-center gap-1 text-xs font-medium text-amber-800">
                  <ShieldAlert className="w-3.5 h-3.5" aria-hidden="true" />
                  May require elevation
                </span>
              )}
            </div>
            <div className="text-xs text-slate-600">
              Package: <strong className="font-mono text-slate-800">{action.wingetPackageId}</strong>{' '}
              · Source: <span className="font-mono">{action.installSource}</span> · {action.reason}
            </div>
            <div className="text-xs text-slate-500">
              Verification: {action.verificationProcedure}
            </div>
          </div>

          <div className="flex items-center gap-2 shrink-0">
            {isRunning ? (
              <button
                type="button"
                onClick={() => handleCancel(action)}
                className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-white bg-red-600 rounded-md hover:bg-red-700 whitespace-nowrap"
              >
                <Square className="w-3 h-3" aria-hidden="true" />
                <span>Cancel</span>
              </button>
            ) : canRetry ? (
              <button
                type="button"
                onClick={() => handleRetry(action)}
                className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-slate-700 bg-white border border-slate-300 rounded-md hover:bg-slate-50 whitespace-nowrap"
              >
                <RotateCcw className="w-3.5 h-3.5" aria-hidden="true" />
                <span>Prepare Retry</span>
              </button>
            ) : !isDiagnostic ? (
              <button
                type="button"
                onClick={() => handleExecute(action)}
                disabled={
                  runningActionId !== null ||
                  effectiveStatus === 'verified'
                }
                className="inline-flex items-center gap-1.5 px-3.5 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 disabled:opacity-50 whitespace-nowrap"
              >
                <ShieldCheck className="w-3.5 h-3.5" aria-hidden="true" />
                <span>
                  {effectiveStatus === 'verified' ? 'Verified' : 'Approve & Run'}
                </span>
              </button>
            ) : null}
          </div>
        </div>

        <div className="bg-slate-50 border border-slate-200 rounded-md px-3 py-2 font-mono text-xs text-slate-800 overflow-x-auto">
          {action.command.executable} {action.command.args.join(' ')}
        </div>

        {action.expectedChanges.length > 0 && (
          <ul className="text-xs text-slate-600 list-disc pl-5 space-y-0.5">
            {action.expectedChanges.map((change, idx) => (
              <li key={idx}>{change}</li>
            ))}
          </ul>
        )}

        {logs.length > 0 && (
          <pre className="bg-slate-900 text-slate-100 rounded-md p-3 font-mono text-xs max-h-48 overflow-y-auto whitespace-pre-wrap">
            {logs.join('\n')}
          </pre>
        )}
      </div>
    );
  };

  return (
    <div className="space-y-6">
      {/* Tool Setup & Version Selector */}
      <div className="bg-white border border-slate-200 rounded-lg p-5 space-y-4">
        <div>
          <h2 className="text-sm font-semibold text-slate-900">
            Version-Aware Tool Installer
          </h2>
          <p className="text-xs text-slate-500 mt-0.5">
            Select a built-in catalogue tool, verify package availability, and generate a single-use server plan.
          </p>
        </div>

        <div className="flex flex-wrap items-end gap-3">
          <div className="min-w-[200px]">
            <label htmlFor="setup-tool-select" className="block text-xs font-medium text-slate-700 mb-1">
              Catalogue Tool
            </label>
            <select
              id="setup-tool-select"
              value={selectedToolId}
              onChange={(e) => {
                setSelectedToolId(e.target.value);
                setAvailability(null);
              }}
              className="w-full px-3 py-2 text-sm border border-slate-200 rounded-md bg-white focus:outline-none focus:border-emerald-600"
            >
              {catalogue.map((t) => (
                <option key={t.id} value={t.id}>
                  {t.displayName} ({t.wingetPackageId})
                </option>
              ))}
            </select>
          </div>

          <div className="w-44">
            <label htmlFor="setup-version-input" className="block text-xs font-medium text-slate-700 mb-1">
              Target Version (optional)
            </label>
            <input
              id="setup-version-input"
              type="text"
              value={targetVersionInput}
              onChange={(e) => setTargetVersionInput(e.target.value)}
              placeholder="e.g. 22.14.0 or latest"
              className="w-full px-3 py-2 text-sm font-mono border border-slate-200 rounded-md focus:outline-none focus:border-emerald-600"
            />
          </div>

          <button
            type="button"
            onClick={handleCheckAvail}
            disabled={checkingAvail}
            className="px-3 py-2 text-xs font-medium text-slate-700 border border-slate-200 rounded-md hover:bg-slate-50 disabled:opacity-50 whitespace-nowrap"
          >
            {checkingAvail ? 'Checking...' : 'Check Availability'}
          </button>

          <button
            type="button"
            onClick={() => handlePreparePlan('install')}
            className="inline-flex items-center gap-1.5 px-3.5 py-2 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 whitespace-nowrap"
          >
            <Wrench className="w-3.5 h-3.5" aria-hidden="true" />
            <span>Prepare Install Plan</span>
          </button>
        </div>

        {availability && (
          <div className="bg-slate-50 border border-slate-200 rounded-md px-3 py-2 text-xs flex items-center justify-between gap-4">
            <span className="text-slate-700">
              <strong className="font-mono">{availability.packageId}</strong>: {availability.message}
            </span>
            <StatusIndicator
              state={availability.available ? 'satisfied' : 'warning'}
              label={availability.available ? 'Available' : 'Unavailable'}
            />
          </div>
        )}
      </div>

      {/* Developer Profiles Section */}
      <div className="bg-white border border-slate-200 rounded-lg p-5 space-y-4">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div>
            <h2 className="text-sm font-semibold text-slate-900">
              Development Profiles
            </h2>
            <p className="text-xs text-slate-500 mt-0.5">
              Validate workstation readiness against role profiles or customize profile rules.
            </p>
          </div>
          <div className="flex items-center gap-2">
            <select
              aria-label="Select development profile"
              value={selectedProfileId}
              onChange={(e) => setSelectedProfileId(e.target.value)}
              className="px-3 py-1.5 text-xs border border-slate-200 rounded-md bg-white focus:outline-none focus:border-emerald-600"
            >
              {profiles.map((p) => (
                <option key={p.id} value={p.id}>
                  {p.name}
                </option>
              ))}
            </select>
            <button
              type="button"
              onClick={() => void onCheckProfile(selectedProfileId)}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-white bg-emerald-600 rounded-md hover:bg-emerald-700 whitespace-nowrap"
            >
              <Layers className="w-3.5 h-3.5" aria-hidden="true" />
              <span>Validate Profile</span>
            </button>
            <button
              type="button"
              onClick={openProfileEditor}
              className="px-3 py-1.5 text-xs font-medium text-slate-700 border border-slate-200 rounded-md hover:bg-slate-50 whitespace-nowrap"
            >
              Edit / Export JSON
            </button>
          </div>
        </div>

        {profileError && (
          <div className="text-xs text-red-700">{profileError}</div>
        )}

        {editingProfile && (
          <div className="space-y-2 border border-slate-200 rounded-md p-3 bg-slate-50">
            <textarea
              value={profileJsonEditor}
              onChange={(e) => setProfileJsonEditor(e.target.value)}
              rows={10}
              aria-label="Profile JSON definition"
              className="w-full p-2 font-mono text-xs border border-slate-200 rounded bg-white"
            />
            <div className="flex items-center justify-end gap-2">
              <button
                type="button"
                onClick={() => setEditingProfile(false)}
                className="px-3 py-1 text-xs font-medium text-slate-600 border border-slate-200 rounded bg-white"
              >
                Cancel
              </button>
              <button
                type="button"
                onClick={() => void handleSaveProfileJson()}
                className="px-3 py-1 text-xs font-medium text-white bg-emerald-600 rounded"
              >
                Save Profile
              </button>
            </div>
          </div>
        )}

        {activeProfileReport && (
          <div className="border border-slate-200 rounded-md overflow-hidden">
            <div className="px-4 py-2.5 bg-slate-50 border-b border-slate-200 flex items-center justify-between text-xs">
              <span className="font-semibold text-slate-900">
                {activeProfileReport.profile.name} ({activeProfileReport.requiredSatisfied}/
                {activeProfileReport.requiredTotal} required)
              </span>
              <StatusIndicator
                state={activeProfileReport.ready ? 'satisfied' : 'mismatch'}
                label={activeProfileReport.ready ? 'Profile Ready' : 'Missing Requirements'}
              />
            </div>
            <div className="divide-y divide-slate-200">
              {activeProfileReport.checks.map((c) => (
                <div
                  key={c.rule.toolId}
                  className="px-4 py-2 flex flex-wrap items-center justify-between gap-3 text-xs"
                >
                  <div className="flex items-center gap-2.5">
                    <StatusIndicator state={c.status as SemanticState} />
                    <span className="font-medium text-slate-900">{c.displayName}</span>
                    <span className="text-slate-500">
                      ({c.rule.required ? 'Required' : 'Optional'} · {c.rule.compatibleRange})
                    </span>
                  </div>
                  <span className="text-slate-600">{c.summary}</span>
                </div>
              ))}
            </div>
          </div>
        )}
      </div>

      {actionError && (
        <div
          role="alert"
          className="bg-white border border-red-200 rounded-lg p-4 text-sm text-red-700"
        >
          {actionError}
        </div>
      )}

      {/* Active Remediation Plan */}
      {!activePlan || activePlan.actions.length === 0 ? (
        <div className="bg-white border border-slate-200 rounded-lg p-8 text-center space-y-2">
          <CheckCircle2 className="w-6 h-6 text-emerald-600 mx-auto" aria-hidden="true" />
          <div className="text-sm font-medium text-slate-900">
            No pending setup actions
          </div>
          <p className="text-xs text-slate-500 max-w-md mx-auto">
            Prepare an installation above, run a Project Doctor check, or validate a Development Profile to review and execute remediation actions.
          </p>
        </div>
      ) : (
        <div className="bg-white border border-slate-200 rounded-lg overflow-hidden">
          <div className="px-4 py-3 border-b border-slate-200 flex flex-wrap items-center justify-between gap-2">
            <div>
              <h3 className="text-sm font-semibold text-slate-900">
                Active Remediation Plan
              </h3>
              <p className="text-xs text-slate-500">
                Each action executes at most once and expires at{' '}
                {new Date(activePlan.expiresAt).toLocaleTimeString()}.
              </p>
            </div>
            <span className="text-xs font-mono text-slate-500">{activePlan.planId}</span>
          </div>

          {groupedActions.installs.length > 0 && (
            <div className="border-b border-slate-200">
              <div className="px-4 py-2 bg-slate-50 text-xs font-semibold text-slate-600">
                Missing Tools to Install ({groupedActions.installs.length})
              </div>
              <div className="divide-y divide-slate-200">
                {groupedActions.installs.map(renderActionCard)}
              </div>
            </div>
          )}

          {groupedActions.updates.length > 0 && (
            <div className="border-b border-slate-200">
              <div className="px-4 py-2 bg-slate-50 text-xs font-semibold text-slate-600">
                Version Upgrades & Repairs ({groupedActions.updates.length})
              </div>
              <div className="divide-y divide-slate-200">
                {groupedActions.updates.map(renderActionCard)}
              </div>
            </div>
          )}

          {groupedActions.investigations.length > 0 && (
            <div>
              <div className="px-4 py-2 bg-slate-50 text-xs font-semibold text-slate-600">
                Investigation Required (Manual Verification) ({groupedActions.investigations.length})
              </div>
              <div className="divide-y divide-slate-200">
                {groupedActions.investigations.map(renderActionCard)}
              </div>
            </div>
          )}
        </div>
      )}
    </div>
  );
}
