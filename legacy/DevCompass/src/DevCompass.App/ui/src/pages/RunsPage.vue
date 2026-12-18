<script setup lang="ts">
import { nextTick, onMounted, ref, watch } from 'vue';
import {
  AlertCircle,
  Check,
  CheckCircle2,
  Copy,
  Play,
  RefreshCw,
  Square,
  Terminal,
  XCircle
} from '@lucide/vue';
import { useCompassStore } from '../stores/compassStore';
import { useRunsStore } from '../stores/runsStore';
import type { RunSummary } from '../types/actions';

const compassStore = useCompassStore();
const runsStore = useRunsStore();
const autoScroll = ref(true);
const stoppingId = ref<string | null>(null);
const copiedOutput = ref(false);
const outputContainerRef = ref<HTMLPreElement | null>(null);

onMounted(() => {
  void runsStore.refreshRuns();
});

watch(
  () => runsStore.selectedLines.length,
  async () => {
    if (!autoScroll.value) return;
    await nextTick();
    if (outputContainerRef.value) {
      outputContainerRef.value.scrollTop = outputContainerRef.value.scrollHeight;
    }
  }
);

function badgeClass(status: string): string {
  switch (status) {
    case 'running':
      return 'text-bg-success';
    case 'failed':
      return 'text-bg-danger';
    default:
      return 'text-bg-secondary';
  }
}

function formatRunStatus(run: RunSummary): string {
  if (run.status === 'running') return 'Running';
  if (run.status === 'failed') {
    return run.exitCode !== null ? `Failed (exit ${run.exitCode})` : 'Failed';
  }
  if (run.exitCode === 0) return 'Completed (0)';
  return run.exitCode !== null ? `Stopped (${run.exitCode})` : 'Stopped';
}

async function handleStop(runId: string): Promise<void> {
  stoppingId.value = runId;
  try {
    await runsStore.stopRun(runId);
  } finally {
    stoppingId.value = null;
  }
}

async function copyOutput(): Promise<void> {
  if (runsStore.selectedLines.length === 0) return;
  try {
    const text = runsStore.selectedLines.map((l) => l.text).join('\n');
    await navigator.clipboard.writeText(text);
    copiedOutput.value = true;
    compassStore.announce('Copied run output to clipboard.');
    window.setTimeout(() => {
      copiedOutput.value = false;
    }, 1500);
  } catch {
    compassStore.announce('Could not copy run output.');
  }
}
</script>

<template>
  <section class="dc-page-container">
    <header class="dc-page-header">
      <div>
        <h1 class="h4 mb-1 d-flex align-items-center gap-2">
          <Terminal :size="20" aria-hidden="true" class="dc-pane-icon" />
          <span>Runs</span>
        </h1>
        <p class="small text-body-secondary mb-0">
          Active and recent local process runs (last 5,000 lines kept per run; Job Objects terminate child trees on Stop/Quit).
        </p>
      </div>

      <button
        type="button"
        class="btn btn-outline-primary btn-sm d-inline-flex align-items-center gap-1"
        :disabled="runsStore.loading"
        @click="runsStore.refreshRuns()"
      >
        <RefreshCw :size="14" :class="{ 'dc-spin': runsStore.loading }" aria-hidden="true" />
        <span>Refresh</span>
      </button>
    </header>

    <div v-if="runsStore.error" class="alert alert-danger mb-0" role="alert">
      {{ runsStore.error }}
    </div>

    <div v-if="runsStore.runs.length === 0" class="dc-empty-state">
      <Terminal :size="26" aria-hidden="true" class="mb-2 opacity-75" />
      <p class="fw-semibold mb-1">No runs started yet</p>
      <p class="small text-body-secondary mb-0">
        Scan a repository in the Workspace and click <strong>Run</strong> on an ASP.NET Core project, package.json script, or saved command.
      </p>
    </div>

    <div v-else class="row g-3">
      <div class="col-lg-4">
        <div class="d-flex flex-column gap-2" role="list" aria-label="Process runs">
          <button
            v-for="run in runsStore.runs"
            :key="run.id"
            type="button"
            role="listitem"
            class="dc-run-row"
            :class="{ 'is-selected': runsStore.selectedRun?.id === run.id }"
            :aria-current="runsStore.selectedRun?.id === run.id ? 'true' : undefined"
            @click="runsStore.selectedRunId = run.id"
          >
            <div class="d-flex align-items-start gap-2 min-w-0">
              <Play v-if="run.status === 'running'" :size="15" aria-hidden="true" class="mt-1 text-success flex-shrink-0" />
              <XCircle v-else-if="run.status === 'failed'" :size="15" aria-hidden="true" class="mt-1 text-danger flex-shrink-0" />
              <CheckCircle2 v-else-if="run.exitCode === 0" :size="15" aria-hidden="true" class="mt-1 text-success flex-shrink-0" />
              <Square v-else :size="14" aria-hidden="true" class="mt-1 text-body-secondary flex-shrink-0" />

              <div class="min-w-0">
                <div class="fw-semibold small text-truncate">{{ run.applicationName }} — {{ run.label }}</div>
                <div class="small text-body-secondary text-truncate">
                  {{ run.repositoryName }} • {{ new Date(run.startedAtUtc).toLocaleTimeString() }}
                </div>
              </div>
            </div>

            <span class="badge flex-shrink-0" :class="badgeClass(run.status)">
              {{ formatRunStatus(run) }}
            </span>
          </button>
        </div>
      </div>

      <div v-if="runsStore.selectedRun" class="col-lg-8">
        <div class="card overflow-hidden">
          <div class="card-header d-flex flex-wrap justify-content-between align-items-start gap-2">
            <div class="min-w-0">
              <div class="d-flex flex-wrap align-items-center gap-2">
                <h2 class="h6 mb-0">
                  {{ runsStore.selectedRun.applicationName }} — {{ runsStore.selectedRun.label }}
                </h2>
                <span class="badge" :class="badgeClass(runsStore.selectedRun.status)">
                  {{ formatRunStatus(runsStore.selectedRun) }}
                </span>
              </div>
              <div class="small text-body-secondary text-break mt-1">
                <code>{{ runsStore.selectedRun.executable }} {{ runsStore.selectedRun.arguments.join(' ') }}</code>
                • <code>{{ runsStore.selectedRun.workingDirectory }}</code>
              </div>
            </div>

            <div class="d-flex flex-wrap align-items-center gap-2 flex-shrink-0">
              <div class="form-check form-check-inline mb-0 small">
                <input id="auto-scroll-check" v-model="autoScroll" type="checkbox" class="form-check-input" />
                <label for="auto-scroll-check" class="form-check-label">Auto-scroll</label>
              </div>
              <button
                type="button"
                class="btn btn-outline-secondary btn-sm d-inline-flex align-items-center gap-1"
                :disabled="runsStore.selectedLines.length === 0"
                @click="copyOutput()"
              >
                <Check v-if="copiedOutput" :size="13" aria-hidden="true" />
                <Copy v-else :size="13" aria-hidden="true" />
                <span>{{ copiedOutput ? 'Copied' : 'Copy' }}</span>
              </button>
              <button
                v-if="runsStore.selectedRun.status === 'running'"
                type="button"
                class="btn btn-danger btn-sm d-inline-flex align-items-center gap-1"
                :disabled="stoppingId === runsStore.selectedRun.id"
                @click="handleStop(runsStore.selectedRun.id)"
              >
                <Square :size="13" aria-hidden="true" />
                <span>{{ stoppingId === runsStore.selectedRun.id ? 'Stopping...' : 'Stop' }}</span>
              </button>
            </div>
          </div>

          <div
            v-if="runsStore.selectedRun.status === 'failed'"
            class="alert alert-danger rounded-0 border-0 border-bottom mb-0 py-2 px-3 small d-flex align-items-center gap-2"
            role="status"
          >
            <AlertCircle :size="15" aria-hidden="true" class="flex-shrink-0" />
            <span>
              Process failed<template v-if="runsStore.selectedRun.exitCode !== null"> with exit code {{ runsStore.selectedRun.exitCode }}</template>. Check stderr output below.
            </span>
          </div>

          <div class="card-body p-0">
            <pre
              ref="outputContainerRef"
              class="dc-terminal-pre"
            ><template v-if="runsStore.selectedLines.length === 0">(Waiting for output...)</template><div
              v-for="line in runsStore.selectedLines"
              :key="line.sequence"
              :class="{
                'dc-terminal-stderr': line.stream === 'stderr',
                'dc-terminal-system': line.stream === 'system'
              }"
            >{{ line.text }}</div></pre>
          </div>

          <div class="card-footer small text-body-secondary d-flex flex-wrap justify-content-between gap-2">
            <span>Lines buffered: {{ runsStore.selectedLines.length }} / 5000</span>
            <span>
              Started: {{ new Date(runsStore.selectedRun.startedAtUtc).toLocaleTimeString() }}
              <template v-if="runsStore.selectedRun.endedAtUtc">
                • Ended: {{ new Date(runsStore.selectedRun.endedAtUtc).toLocaleTimeString() }}
              </template>
            </span>
          </div>
        </div>
      </div>
    </div>
  </section>
</template>
