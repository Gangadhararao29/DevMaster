import { defineStore } from 'pinia';
import { computed, ref } from 'vue';
import * as actionsApi from '../api/actionsApi';
import { formatError } from './compassStore';
import type {
  CommandApprovalDetails,
  RunOutputLine,
  RunSummary,
  StartRunRequest
} from '../types/actions';

export const useRunsStore = defineStore('runs', () => {
  const runs = ref<RunSummary[]>([]);
  const selectedRunId = ref<string | null>(null);
  const linesByRunId = ref<Record<string, RunOutputLine[]>>({});
  const loading = ref(false);
  const error = ref<string | null>(null);
  const approvalPrompt = ref<CommandApprovalDetails | null>(null);
  const activeControllers = new Map<string, AbortController>();

  const activeRunCount = computed(() => runs.value.filter((r) => r.status === 'running').length);
  const selectedRun = computed(() => runs.value.find((r) => r.id === selectedRunId.value) ?? runs.value[0] ?? null);
  const selectedLines = computed(() => {
    const id = selectedRun.value?.id;
    return id ? linesByRunId.value[id] ?? [] : [];
  });

  function upsertRun(summary: RunSummary): void {
    const idx = runs.value.findIndex((r) => r.id === summary.id);
    if (idx >= 0) {
      runs.value[idx] = summary;
    } else {
      runs.value.unshift(summary);
    }
  }

  function appendLine(runId: string, line: RunOutputLine): void {
    const existing = linesByRunId.value[runId] ?? [];
    if (existing.length > 0 && existing[existing.length - 1].sequence >= line.sequence) {
      return;
    }
    const next = [...existing, line];
    if (next.length > 5000) {
      next.splice(0, next.length - 5000);
    }
    linesByRunId.value[runId] = next;
  }

  function ensureStream(runId: string): void {
    if (activeControllers.has(runId)) return;

    const controller = new AbortController();
    activeControllers.set(runId, controller);

    void actionsApi
      .streamRunOutput(
        runId,
        (line) => appendLine(runId, line),
        (summary) => upsertRun(summary),
        controller.signal
      )
      .catch(() => {
        // Stream ended or aborted.
      })
      .finally(() => {
        activeControllers.delete(runId);
      });
  }

  async function refreshRuns(): Promise<void> {
    loading.value = true;
    error.value = null;
    try {
      const list = await actionsApi.listRuns();
      runs.value = list;
      if (!selectedRunId.value && list.length > 0) {
        selectedRunId.value = list[0].id;
      }
      for (const r of list) {
        if (r.status === 'running' || !(r.id in linesByRunId.value)) {
          ensureStream(r.id);
        }
      }
    } catch (err) {
      error.value = formatError(err, 'Could not load runs.');
    } finally {
      loading.value = false;
    }
  }

  async function startRun(request: StartRunRequest): Promise<RunSummary | null> {
    error.value = null;
    const response = await actionsApi.startRun(request);
    if (response.approvalRequired) {
      approvalPrompt.value = response.approvalRequired;
      return null;
    }
    if (response.run) {
      upsertRun(response.run);
      selectedRunId.value = response.run.id;
      linesByRunId.value[response.run.id] = [];
      ensureStream(response.run.id);
      return response.run;
    }
    return null;
  }

  async function confirmApprovalAndStart(): Promise<RunSummary | null> {
    const pending = approvalPrompt.value;
    if (!pending) return null;
    approvalPrompt.value = null;
    return startRun({ ...pending.request, approve: true });
  }

  function cancelApproval(): void {
    approvalPrompt.value = null;
  }

  async function stopRun(runId: string): Promise<void> {
    error.value = null;
    try {
      const updated = await actionsApi.stopRun(runId);
      upsertRun(updated);
    } catch (err) {
      error.value = formatError(err, 'Could not stop run.');
    }
  }

  return {
    runs,
    selectedRunId,
    selectedRun,
    selectedLines,
    linesByRunId,
    activeRunCount,
    loading,
    error,
    approvalPrompt,
    refreshRuns,
    startRun,
    confirmApprovalAndStart,
    cancelApproval,
    stopRun
  };
});
