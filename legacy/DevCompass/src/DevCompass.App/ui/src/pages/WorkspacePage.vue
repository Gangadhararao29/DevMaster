<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue';
import { RouterLink, useRouter } from 'vue-router';
import {
  Check,
  Code2,
  Copy,
  Folder,
  FolderGit2,
  FolderOpen,
  FolderSearch,
  GitBranch,
  Laptop,
  Pencil,
  Play,
  Plus,
  RefreshCw,
  SlidersHorizontal,
  Sparkles,
  Star,
  Terminal
} from '@lucide/vue';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import EnvironmentPanel from '../components/EnvironmentPanel.vue';
import IdePickerDialog, { type IdePickerMode } from '../components/IdePickerDialog.vue';
import ReadmePanel from '../components/ReadmePanel.vue';
import * as actionsApi from '../api/actionsApi';
import * as configApi from '../api/configApi';
import { formatError, useCompassStore } from '../stores/compassStore';
import { useRunsStore } from '../stores/runsStore';
import { SUPPORTED_IDE_IDS, useSystemStore } from '../stores/systemStore';
import type { LaunchActionRequest, ProjectDiscoveryResult, RepositoryScanResult } from '../types/actions';
import { buildGitHubLinks, resolvePathUnderRoot, type RepositoryRecord } from '../types/config';

const SELECTED_REPO_STORAGE_KEY = 'devcompass.ui.selectedRepoByApp';
const ENV_WIDTH_STORAGE_KEY = 'devcompass.ui.envPanelWidthPct';

const store = useCompassStore();
const runsStore = useRunsStore();
const systemStore = useSystemStore();
const router = useRouter();

const copiedKey = ref<string | null>(null);
const actionMessage = ref<{ type: 'success' | 'info' | 'danger'; text: string; details?: string | null } | null>(null);

// Root folder quick-setup on first launch
const masterFolderPath = ref('');
const masterAppName = ref('');
const masterScanning = ref(false);
const includeDiscoveredFolders = ref(true);
const firstLaunchPreview = ref<ProjectDiscoveryResult | null>(null);

// Rediscover banner for existing project
const rediscoverResult = ref<ProjectDiscoveryResult | null>(null);
const rediscovering = ref(false);

// Per-repo project scan results
const scanResults = ref<Record<string, RepositoryScanResult>>({});
const scanningRepoIds = ref<Record<string, boolean>>({});

// Selected repository per project (persisted locally for convenience)
function loadRepoSelectionMap(): Record<string, string> {
  try {
    const raw = window.localStorage.getItem(SELECTED_REPO_STORAGE_KEY);
    if (raw) {
      const parsed = JSON.parse(raw) as unknown;
      if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
        return parsed as Record<string, string>;
      }
    }
  } catch {
    // Ignore storage access errors.
  }
  return {};
}

function saveRepoSelectionMap(map: Record<string, string>): void {
  try {
    window.localStorage.setItem(SELECTED_REPO_STORAGE_KEY, JSON.stringify(map));
  } catch {
    // Ignore storage access errors.
  }
}

function loadEnvWidthPct(): number {
  try {
    const raw = window.localStorage.getItem(ENV_WIDTH_STORAGE_KEY);
    const num = raw ? Number(raw) : NaN;
    if (Number.isFinite(num) && num >= 25 && num <= 65) {
      return Math.round(num);
    }
  } catch {
    // Ignore storage access errors.
  }
  return 42;
}

const selectedRepoByApp = ref<Record<string, string>>(loadRepoSelectionMap());
const envWidthPct = ref<number>(loadEnvWidthPct());
const splitContainerRef = ref<HTMLDivElement | null>(null);
const isResizing = ref(false);

// Production confirmation dialog state
const prodConfirm = ref<{
  open: boolean;
  action: string;
  payload: LaunchActionRequest;
  message: string;
} | null>(null);

// Preferred IDE picker / fallback dialog state
const ideDialog = ref<{
  open: boolean;
  mode: IdePickerMode;
  repositoryId: string;
}>({
  open: false,
  mode: 'select',
  repositoryId: ''
});

onMounted(() => {
  void systemStore.loadTools();
});

const selectedRepository = computed<RepositoryRecord | null>(() => {
  const app = store.selectedApp;
  if (!app || app.repositories.length === 0) return null;
  const savedRepoId = selectedRepoByApp.value[app.id];
  return app.repositories.find((r) => r.id === savedRepoId) ?? app.repositories[0];
});

const selectedRepoEffectivePath = computed(() => {
  if (!store.selectedApp || !selectedRepository.value) {
    return { path: '', isOverride: false };
  }
  return store.effectiveRepoPath(selectedRepository.value, store.selectedApp.rootPath);
});

const selectedRepoGitHubLinks = computed(() => {
  if (!selectedRepository.value) return null;
  return buildGitHubLinks(selectedRepository.value.gitHubUrl, selectedRepository.value.defaultBranch);
});

function selectRepository(repoId: string): void {
  if (!store.selectedApp) return;
  const next = { ...selectedRepoByApp.value, [store.selectedApp.id]: repoId };
  selectedRepoByApp.value = next;
  saveRepoSelectionMap(next);
}

watch(
  () => store.selectedAppId,
  () => {
    rediscoverResult.value = null;
  }
);

function setEnvWidthPct(nextPct: number): void {
  const clamped = Math.min(65, Math.max(25, Math.round(nextPct)));
  envWidthPct.value = clamped;
  try {
    window.localStorage.setItem(ENV_WIDTH_STORAGE_KEY, String(clamped));
  } catch {
    // Ignore storage access errors.
  }
}

function handleResizerPointerMove(event: PointerEvent): void {
  if (!isResizing.value || !splitContainerRef.value) return;
  const rect = splitContainerRef.value.getBoundingClientRect();
  if (rect.width <= 0) return;
  const pct = ((event.clientX - rect.left) / rect.width) * 100;
  setEnvWidthPct(pct);
}

function stopResizing(): void {
  if (!isResizing.value) return;
  isResizing.value = false;
  window.removeEventListener('pointermove', handleResizerPointerMove);
  window.removeEventListener('pointerup', stopResizing);
}

function startResizing(event: PointerEvent): void {
  event.preventDefault();
  isResizing.value = true;
  window.addEventListener('pointermove', handleResizerPointerMove);
  window.addEventListener('pointerup', stopResizing);
}

function handleResizerKeydown(event: KeyboardEvent): void {
  if (event.key === 'ArrowLeft') {
    event.preventDefault();
    setEnvWidthPct(envWidthPct.value - 2);
  } else if (event.key === 'ArrowRight') {
    event.preventDefault();
    setEnvWidthPct(envWidthPct.value + 2);
  }
}

onUnmounted(() => {
  stopResizing();
});

async function copyValue(key: string, value: string): Promise<void> {
  if (!value) return;
  try {
    await navigator.clipboard.writeText(value);
    copiedKey.value = key;
    store.announce('Copied value to clipboard.');
    window.setTimeout(() => {
      if (copiedKey.value === key) copiedKey.value = null;
    }, 1500);
  } catch {
    store.announce('Clipboard copy failed.');
  }
}

async function runAction(action: string, payload: LaunchActionRequest): Promise<void> {
  actionMessage.value = null;
  try {
    const response = await actionsApi.executeAction(action, payload);
    if (response.requiresProductionConfirmation) {
      prodConfirm.value = {
        open: true,
        action,
        payload,
        message: response.message ?? 'Confirm running this action against PRODUCTION.'
      };
      return;
    }

    if (response.result) {
      let copiedHost = false;
      if (response.result.serverNameToCopy) {
        try {
          await navigator.clipboard.writeText(response.result.serverNameToCopy);
          copiedHost = true;
        } catch {
          // Clipboard permission optional.
        }
      }
      const alertType = response.result.requiresManualCompletion ? 'info' : 'success';
      const copyNote = response.result.serverNameToCopy
        ? copiedHost
          ? ` Copied '${response.result.serverNameToCopy}' to clipboard.`
          : ` Copy '${response.result.serverNameToCopy}' manually if needed.`
        : '';
      actionMessage.value = {
        type: alertType,
        text: `${response.result.message}${copyNote}`,
        details: response.result.nextSteps ?? null
      };
    }
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Launch action failed.') };
  }
}

async function confirmProductionAction(): Promise<void> {
  const pending = prodConfirm.value;
  prodConfirm.value = null;
  if (!pending) return;
  await runAction(pending.action, { ...pending.payload, confirmProduction: true });
}

async function scanRepo(repoId: string): Promise<void> {
  actionMessage.value = null;
  scanningRepoIds.value[repoId] = true;
  try {
    scanResults.value[repoId] = await actionsApi.scanRepository(repoId);
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Repository scan failed.') };
  } finally {
    scanningRepoIds.value[repoId] = false;
  }
}

async function startProjectOrCommand(payload: {
  repositoryId: string;
  commandId?: string;
  projectPath?: string;
  scriptName?: string;
}): Promise<void> {
  if (!store.selectedApp) return;
  actionMessage.value = null;
  try {
    const started = await runsStore.startRun({
      applicationId: store.selectedApp.id,
      repositoryId: payload.repositoryId,
      commandId: payload.commandId,
      projectPath: payload.projectPath,
      scriptName: payload.scriptName
    });
    if (started) {
      await router.push('/runs');
    }
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Could not start command.') };
  }
}

async function browseMasterFolder(): Promise<void> {
  try {
    const picked = await configApi.pickFolder(masterFolderPath.value || undefined);
    if (!picked.cancelled && picked.path) {
      masterFolderPath.value = picked.path;
      firstLaunchPreview.value = null;
    }
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Could not open folder picker.') };
  }
}

async function previewProjectDiscovery(): Promise<void> {
  if (!masterFolderPath.value.trim()) return;
  actionMessage.value = null;
  masterScanning.value = true;
  try {
    const res = await actionsApi.discoverProjectRoot(
      masterFolderPath.value.trim(),
      masterAppName.value.trim() || undefined,
      false,
      includeDiscoveredFolders.value
    );
    firstLaunchPreview.value = res.discovery;
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Project root scan failed.') };
  } finally {
    masterScanning.value = false;
  }
}

async function scanAndCreateFromMaster(): Promise<void> {
  if (!masterFolderPath.value.trim()) return;
  actionMessage.value = null;
  masterScanning.value = true;
  try {
    const res = await actionsApi.discoverProjectRoot(
      masterFolderPath.value.trim(),
      masterAppName.value.trim() || undefined,
      true,
      includeDiscoveredFolders.value,
      store.config.revision
    );
    if (res.createdConfig) {
      firstLaunchPreview.value = null;
      await store.loadAll();
      if (res.application) {
        await store.selectApplication(res.application.id);
      }
      actionMessage.value = {
        type: 'success',
        text: `Created project '${res.application?.name ?? res.discovery.suggestedProjectName}' with ${res.discovery.repositories.length} repository/repositories.`
      };
    }
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Project root discovery failed.') };
  } finally {
    masterScanning.value = false;
  }
}

async function rediscoverSelectedProject(): Promise<void> {
  if (!store.selectedApp?.rootPath) return;
  actionMessage.value = null;
  rediscovering.value = true;
  try {
    rediscoverResult.value = await actionsApi.rediscoverProject(store.selectedApp.id);
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Rediscovery failed.') };
  } finally {
    rediscovering.value = false;
  }
}

const newlyDiscoveredRepos = computed(() => {
  if (!rediscoverResult.value || !store.selectedApp) return [];
  const root = store.selectedApp.rootPath;
  const existing = new Set(
    store.selectedApp.repositories.map((r) => resolvePathUnderRoot(root, r.localPath).toLowerCase())
  );
  return rediscoverResult.value.repositories.filter(
    (d) => !existing.has(d.localPath.replace(/[\\/]+$/, '').toLowerCase())
  );
});

const newlyDiscoveredFolders = computed(() => {
  if (!rediscoverResult.value || !store.selectedApp) return [];
  const root = store.selectedApp.rootPath;
  const existing = new Set(
    (store.selectedApp.folders ?? []).map((f) => resolvePathUnderRoot(root, f.localPath).toLowerCase())
  );
  return rediscoverResult.value.folders.filter(
    (d) => !existing.has(d.localPath.replace(/[\\/]+$/, '').toLowerCase())
  );
});

async function applyRediscovery(): Promise<void> {
  if (!store.selectedApp || !rediscoverResult.value) return;
  const updatedApp = JSON.parse(JSON.stringify(store.selectedApp)) as typeof store.selectedApp;
  updatedApp.folders = updatedApp.folders ?? [];

  for (const r of newlyDiscoveredRepos.value) {
    updatedApp.repositories.push({
      id: crypto.randomUUID(),
      name: r.name,
      type: r.suggestedType,
      gitHubUrl: r.gitHubUrl,
      defaultBranch: r.defaultBranch,
      localPath: r.localPath,
      ide: r.suggestedIde,
      commands: []
    });
  }

  for (const f of newlyDiscoveredFolders.value) {
    updatedApp.folders.push({
      id: crypto.randomUUID(),
      name: f.name,
      localPath: f.localPath,
      kind: f.kind,
      notes: ''
    });
  }

  try {
    await store.saveApplication(updatedApp, false);
    rediscoverResult.value = null;
    actionMessage.value = { type: 'success', text: 'Updated project with newly discovered repositories and folders.' };
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Failed to save rediscovered items.') };
  }
}

function formatRepoType(type: string): string {
  switch (type.toLowerCase()) {
    case 'ui':
      return 'UI';
    case 'api':
      return 'API';
    case 'database':
      return 'Database';
    case 'worker':
      return 'Worker';
    case 'shared-library':
    case 'shared':
      return 'Shared Library';
    case 'backend':
      return 'Backend';
    case 'frontend':
      return 'Frontend';
    case 'sql':
      return 'SQL';
    case 'other':
      return 'Other';
    default:
      return type || '';
  }
}

function formatIdeName(ide: string): string {
  switch (ide) {
    case 'visualStudio':
      return 'Visual Studio';
    case 'vsCode':
      return 'VS Code';
    case 'ssms':
      return 'SSMS';
    case 'none':
      return 'None';
    default:
      return ide;
  }
}

function isSupportedIde(ide: string | undefined | null): boolean {
  if (!ide) return false;
  return (SUPPORTED_IDE_IDS as readonly string[]).includes(ide);
}

function isIdeAvailable(ide: string | undefined | null): boolean {
  if (!isSupportedIde(ide)) return false;
  return Boolean(systemStore.getTool(ide!)?.available);
}

async function openPrimaryIde(repo: RepositoryRecord): Promise<void> {
  if (!store.selectedApp) return;
  await systemStore.loadTools();

  const configured = (repo.ide ?? '').trim();
  if (!configured || configured === 'none') {
    ideDialog.value = { open: true, mode: 'select', repositoryId: repo.id };
    return;
  }

  if (isSupportedIde(configured) && isIdeAvailable(configured)) {
    await runAction(configured, {
      applicationId: store.selectedApp.id,
      repositoryId: repo.id
    });
    return;
  }

  ideDialog.value = { open: true, mode: 'unavailable', repositoryId: repo.id };
}

function openIdeOptions(repo: RepositoryRecord): void {
  void systemStore.loadTools();
  ideDialog.value = { open: true, mode: 'change', repositoryId: repo.id };
}

async function handleIdePickerLaunch(payload: { ideId: string; saveAsDefault: boolean }): Promise<void> {
  const appId = store.selectedApp?.id;
  const repoId = ideDialog.value.repositoryId;
  ideDialog.value.open = false;
  if (!appId || !repoId) return;

  try {
    if (payload.saveAsDefault) {
      await store.setRepositoryIde(appId, repoId, payload.ideId);
    }
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Could not save default IDE preference.') };
  }

  await runAction(payload.ideId, {
    applicationId: appId,
    repositoryId: repoId
  });
}

async function handleIdePreferenceSave(ideId: string): Promise<void> {
  const appId = store.selectedApp?.id;
  const repoId = ideDialog.value.repositoryId;
  ideDialog.value.open = false;
  if (!appId || !repoId) return;

  try {
    await store.setRepositoryIde(appId, repoId, ideId);
    actionMessage.value = {
      type: 'success',
      text: ideId === 'none' ? 'Cleared preferred IDE for repository.' : `Saved ${formatIdeName(ideId)} as default IDE.`
    };
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Could not save default IDE preference.') };
  }
}

const ideDialogRepo = computed<RepositoryRecord | null>(() => {
  if (!store.selectedApp || !ideDialog.value.repositoryId) return null;
  return store.selectedApp.repositories.find((r) => r.id === ideDialog.value.repositoryId) ?? null;
});
</script>

<template>
  <div class="dc-page-container">
    <div
      v-if="store.isCorrupt"
      class="alert alert-danger d-flex flex-wrap align-items-center justify-content-between gap-2 mb-0"
      role="alert"
    >
      <div>
        <strong>Corrupt config.json detected:</strong> {{ store.corruptError }}
        <span class="d-block small">Your original file has been preserved untouched.</span>
      </div>
      <div class="d-flex gap-2">
        <button
          v-if="store.backups.length > 0"
          type="button"
          class="btn btn-light btn-sm"
          :disabled="store.saving"
          @click="store.recoverLatestBackup()"
        >
          Restore Latest Backup ({{ store.backups[0].fileName }})
        </button>
        <RouterLink to="/settings" class="btn btn-outline-light btn-sm">
          Manage Backups
        </RouterLink>
      </div>
    </div>

    <div
      v-if="actionMessage"
      class="alert d-flex justify-content-between align-items-start gap-2 mb-0"
      :class="`alert-${actionMessage.type}`"
      role="status"
    >
      <div>
        <div>{{ actionMessage.text }}</div>
        <div v-if="actionMessage.details" class="small mt-1">{{ actionMessage.details }}</div>
      </div>
      <button type="button" class="btn-close" aria-label="Dismiss message" @click="actionMessage = null" />
    </div>

    <div
      v-if="store.error"
      class="alert alert-danger d-flex align-items-center justify-content-between gap-2 mb-0"
      role="alert"
    >
      <span>{{ store.error }}</span>
      <button type="button" class="btn btn-outline-light btn-sm" @click="store.loadAll()">
        <RefreshCw :size="14" aria-hidden="true" /> Retry
      </button>
    </div>

    <div v-if="store.loading" class="alert alert-info mb-0" role="status">
      Loading applications and settings...
    </div>

    <div v-else-if="!store.isCorrupt && store.applications.length === 0" class="card mx-auto my-4" style="max-inline-size: 50rem">
      <div class="card-body p-4">
        <h1 class="h4 mb-2 text-center">Welcome to DevCompass</h1>
        <p class="text-body-secondary mb-4 text-center">
          Select one project root folder to discover repositories (single-repo or multi-repo) and project folders strictly inside that root, or create a project manually.
        </p>

        <div class="border rounded p-3 mb-4 bg-body-tertiary">
          <h2 class="h6 mb-2 d-flex align-items-center gap-2">
            <FolderSearch :size="16" aria-hidden="true" />
            <span>Create Project from Root Folder</span>
          </h2>
          <div class="row g-2 align-items-end">
            <div class="col-md-6">
              <label for="master-folder-input" class="form-label small mb-1">Project Root Folder</label>
              <div class="input-group input-group-sm">
                <input
                  id="master-folder-input"
                  v-model="masterFolderPath"
                  type="text"
                  class="form-control"
                  placeholder="e.g. D:\Code\CompanyProject"
                  @input="firstLaunchPreview = null"
                />
                <button type="button" class="btn btn-outline-secondary" @click="browseMasterFolder()">Browse</button>
              </div>
            </div>
            <div class="col-md-3">
              <label for="master-app-name" class="form-label small mb-1">Project Name (optional)</label>
              <input id="master-app-name" v-model="masterAppName" type="text" class="form-control form-control-sm" placeholder="Folder name" />
            </div>
            <div class="col-md-3 d-flex gap-1">
              <button
                type="button"
                class="btn btn-outline-primary btn-sm flex-grow-1"
                :disabled="masterScanning || !masterFolderPath.trim()"
                @click="previewProjectDiscovery()"
              >
                Preview
              </button>
              <button
                type="button"
                class="btn btn-primary btn-sm flex-grow-1"
                :disabled="masterScanning || !masterFolderPath.trim()"
                @click="scanAndCreateFromMaster()"
              >
                {{ masterScanning ? 'Scanning...' : 'Scan & Add' }}
              </button>
            </div>
          </div>

          <div class="form-check mt-2">
            <input id="include-folders-check" v-model="includeDiscoveredFolders" type="checkbox" class="form-check-input" />
            <label for="include-folders-check" class="form-check-label small">
              Include non-repository folders (e.g. Documentation) as project resources
            </label>
          </div>

          <div v-if="firstLaunchPreview" class="mt-3 pt-3 border-top small">
            <div class="fw-semibold mb-2">
              Project: {{ masterAppName.trim() || firstLaunchPreview.suggestedProjectName }}
              <span class="text-body-secondary fw-normal">({{ firstLaunchPreview.rootPath }})</span>
            </div>
            <div v-if="firstLaunchPreview.repositories.length === 0" class="text-body-secondary mb-2">
              No repositories detected under this folder. You can still create the project and add repositories manually.
            </div>
            <ul v-else class="list-group list-group-flush mb-2">
              <li v-for="repo in firstLaunchPreview.repositories" :key="repo.localPath" class="list-group-item bg-transparent px-0 py-1">
                <strong>{{ repo.name }}</strong>
                <span v-if="repo.suggestedType" class="badge text-bg-primary ms-1">{{ formatRepoType(repo.suggestedType) }}</span>
                <span class="text-body-secondary ms-2"><code>{{ repo.relativePath === '.' ? '.' : repo.relativePath }}</code></span>
                <span v-if="repo.gitHubUrl" class="text-body-secondary ms-2">• {{ repo.gitHubUrl }}</span>
              </li>
            </ul>
            <div v-if="includeDiscoveredFolders && firstLaunchPreview.folders.length > 0" class="text-body-secondary">
              Other folders: {{ firstLaunchPreview.folders.map((f) => f.name).join(', ') }}
            </div>
          </div>
        </div>

        <div class="d-flex flex-wrap justify-content-center gap-2">
          <RouterLink to="/editor?new=1" class="btn btn-outline-primary d-inline-flex align-items-center gap-1">
            <Plus :size="16" aria-hidden="true" />
            <span>Create Manually</span>
          </RouterLink>
          <button
            type="button"
            class="btn btn-outline-secondary d-inline-flex align-items-center gap-1"
            :disabled="store.saving"
            @click="store.loadSampleApplication()"
          >
            <Sparkles :size="16" aria-hidden="true" />
            <span>Load Sample Application</span>
          </button>
          <RouterLink to="/settings" class="btn btn-outline-secondary">
            Import JSON
          </RouterLink>
        </div>
      </div>
    </div>

    <section v-else-if="store.selectedApp" class="d-flex flex-column gap-3 min-w-0">
      <!-- Project Overview Header -->
      <header class="dc-compact-card">
        <div class="d-flex flex-wrap align-items-start justify-content-between gap-2">
          <div class="min-w-0">
            <div class="d-flex align-items-center gap-2 flex-wrap">
              <h1 class="h4 mb-0">{{ store.selectedApp.name }}</h1>
              <span v-for="tag in store.selectedApp.tags" :key="tag" class="dc-tag-pill">
                {{ tag }}
              </span>
            </div>
            <p v-if="store.selectedApp.description" class="text-body-secondary small mt-1 mb-0">
              {{ store.selectedApp.description }}
            </p>
          </div>

          <div class="d-flex flex-wrap gap-2 flex-shrink-0">
            <button
              type="button"
              class="btn btn-outline-warning btn-sm d-inline-flex align-items-center gap-1"
              :aria-pressed="store.isFavourite(store.selectedApp.id)"
              @click="store.toggleFavourite(store.selectedApp.id)"
            >
              <Star :size="14" :fill="store.isFavourite(store.selectedApp.id) ? 'currentColor' : 'none'" aria-hidden="true" />
              <span>{{ store.isFavourite(store.selectedApp.id) ? 'Favourited' : 'Favourite' }}</span>
            </button>
            <RouterLink
              :to="`/editor?appId=${encodeURIComponent(store.selectedApp.id)}`"
              class="btn btn-outline-primary btn-sm d-inline-flex align-items-center gap-1"
            >
              <Pencil :size="14" aria-hidden="true" />
              <span>Edit</span>
            </RouterLink>
          </div>
        </div>

        <p v-if="store.selectedApp.notes" class="mt-2 mb-0 small bg-body-tertiary p-2 rounded border">
          {{ store.selectedApp.notes }}
        </p>

        <div
          v-if="store.selectedApp.rootPath"
          class="mt-2 pt-2 border-top d-flex flex-wrap align-items-center justify-content-between gap-2 small"
        >
          <div class="d-flex flex-wrap align-items-center gap-2 min-w-0">
            <span class="text-body-secondary fw-semibold">Root:</span>
            <code class="text-break">{{ store.selectedApp.rootPath }}</code>
            <button
              type="button"
              class="btn btn-outline-secondary btn-sm py-0 px-1"
              aria-label="Copy project root path"
              title="Copy project root path"
              @click="copyValue(`root:${store.selectedApp.id}`, store.selectedApp.rootPath)"
            >
              <Check v-if="copiedKey === `root:${store.selectedApp.id}`" :size="12" aria-hidden="true" />
              <Copy v-else :size="12" aria-hidden="true" />
            </button>
          </div>

          <div class="d-flex flex-wrap gap-1">
            <button
              type="button"
              class="btn btn-outline-secondary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
              @click="runAction('folder', { applicationId: store.selectedApp.id, folderId: '__root__' })"
            >
              <FolderOpen :size="13" aria-hidden="true" />
              <span>Open Root</span>
            </button>
            <button
              type="button"
              class="btn btn-outline-secondary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
              @click="runAction('vsCode', { applicationId: store.selectedApp.id, folderId: '__root__' })"
            >
              <Code2 :size="13" aria-hidden="true" />
              <span>VS Code</span>
            </button>
            <button
              type="button"
              class="btn btn-outline-success btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
              :disabled="rediscovering"
              @click="rediscoverSelectedProject()"
            >
              <FolderSearch :size="13" aria-hidden="true" />
              <span>{{ rediscovering ? 'Rediscovering...' : 'Rediscover' }}</span>
            </button>
          </div>
        </div>

        <div v-if="rediscoverResult" class="alert alert-info mt-2 mb-0 small">
          <div class="d-flex flex-wrap justify-content-between align-items-center gap-2">
            <div>
              <strong>Rediscovery complete:</strong>
              Found {{ newlyDiscoveredRepos.length }} new repository/repositories and {{ newlyDiscoveredFolders.length }} new folder(s).
            </div>
            <div class="d-flex gap-2">
              <button
                v-if="newlyDiscoveredRepos.length > 0 || newlyDiscoveredFolders.length > 0"
                type="button"
                class="btn btn-primary btn-sm py-0"
                :disabled="store.saving"
                @click="applyRediscovery()"
              >
                Add New Items
              </button>
              <button type="button" class="btn btn-outline-secondary btn-sm py-0" @click="rediscoverResult = null">
                Dismiss
              </button>
            </div>
          </div>
        </div>

        <div v-if="store.selectedApp.folders && store.selectedApp.folders.length > 0" class="mt-2 pt-2 border-top">
          <div class="small fw-semibold text-body-secondary mb-2 d-flex align-items-center gap-1">
            <Folder :size="14" aria-hidden="true" />
            <span>Project Folders ({{ store.selectedApp.folders.length }})</span>
          </div>
          <div class="d-flex flex-wrap gap-2">
            <div
              v-for="folder in store.selectedApp.folders"
              :key="folder.id"
              class="border rounded px-2 py-1 bg-body-tertiary d-flex flex-wrap align-items-center gap-2 small"
            >
              <span class="fw-semibold">{{ folder.name }}</span>
              <span v-if="folder.kind" class="badge text-bg-light border text-uppercase">{{ folder.kind }}</span>
              <code class="text-break">{{ resolvePathUnderRoot(store.selectedApp.rootPath, folder.localPath) }}</code>
              <div class="d-flex gap-1">
                <button
                  type="button"
                  class="btn btn-outline-secondary btn-sm py-0 px-2"
                  @click="runAction('folder', { applicationId: store.selectedApp.id, folderId: folder.id })"
                >
                  Folder
                </button>
                <button
                  type="button"
                  class="btn btn-outline-primary btn-sm py-0 px-2"
                  @click="runAction('vsCode', { applicationId: store.selectedApp.id, folderId: folder.id })"
                >
                  VS Code
                </button>
                <button
                  type="button"
                  class="btn btn-outline-secondary btn-sm py-0 px-2"
                  @click="runAction('terminal', { applicationId: store.selectedApp.id, folderId: folder.id })"
                >
                  Terminal
                </button>
              </div>
            </div>
          </div>
        </div>
      </header>

      <!-- Repository Selector & Active Repository Bar -->
      <section class="dc-compact-card" aria-labelledby="repo-selector-heading">
        <div class="d-flex flex-wrap align-items-center justify-content-between gap-2 mb-2">
          <h2 id="repo-selector-heading" class="h6 mb-0 d-flex align-items-center gap-2">
            <FolderGit2 :size="16" aria-hidden="true" class="dc-pane-icon" />
            <span>Repositories ({{ store.selectedApp.repositories.length }})</span>
          </h2>
          <RouterLink
            :to="`/editor?appId=${encodeURIComponent(store.selectedApp.id)}`"
            class="btn btn-outline-secondary btn-sm py-0 px-2"
          >
            Manage Repositories
          </RouterLink>
        </div>

        <div v-if="store.selectedApp.repositories.length === 0" class="small text-body-secondary">
          No repositories configured yet.
          <RouterLink :to="`/editor?appId=${encodeURIComponent(store.selectedApp.id)}`">Add a repository in the Editor</RouterLink>.
        </div>

        <template v-else>
          <div role="tablist" aria-label="Project repositories" class="dc-repo-tablist">
            <button
              v-for="repo in store.selectedApp.repositories"
              :key="repo.id"
              type="button"
              role="tab"
              class="dc-repo-tab"
              :class="{ 'is-selected': selectedRepository?.id === repo.id }"
              :aria-selected="selectedRepository?.id === repo.id"
              @click="selectRepository(repo.id)"
            >
              <FolderGit2 :size="14" aria-hidden="true" class="flex-shrink-0" />
              <span class="text-truncate">{{ repo.name }}</span>
              <span v-if="formatRepoType(repo.type)" class="badge text-bg-light border">
                {{ formatRepoType(repo.type) }}
              </span>
              <span v-if="repo.ide" class="small text-body-secondary d-none d-sm-inline">
                • {{ formatIdeName(repo.ide) }}
              </span>
            </button>
          </div>

          <div v-if="selectedRepository" class="mt-3 pt-3 border-top">
            <div class="d-flex flex-wrap align-items-start justify-content-between gap-3">
              <div class="min-w-0 flex-grow-1">
                <div class="d-flex flex-wrap align-items-center gap-2">
                  <h3 class="h5 mb-0">{{ selectedRepository.name }}</h3>
                  <span v-if="formatRepoType(selectedRepository.type)" class="badge text-bg-primary">
                    {{ formatRepoType(selectedRepository.type) }}
                  </span>
                  <span v-if="selectedRepository.defaultBranch" class="dc-meta-chip">
                    <GitBranch :size="12" aria-hidden="true" />
                    <span>{{ selectedRepository.defaultBranch }}</span>
                  </span>
                  <span v-if="selectedRepository.ide" class="dc-meta-chip">
                    <Laptop :size="12" aria-hidden="true" />
                    <span>IDE: {{ formatIdeName(selectedRepository.ide) }}</span>
                    <span
                      v-if="systemStore.toolsLoaded && isSupportedIde(selectedRepository.ide) && !isIdeAvailable(selectedRepository.ide)"
                      class="text-warning fw-semibold"
                    >
                      (Unavailable)
                    </span>
                  </span>
                </div>

                <div
                  v-if="selectedRepoEffectivePath.path"
                  class="small mt-2 d-flex flex-wrap align-items-center gap-2"
                >
                  <code class="text-break">{{ selectedRepoEffectivePath.path }}</code>
                  <button
                    type="button"
                    class="btn btn-outline-secondary btn-sm py-0 px-1"
                    :aria-label="`Copy path for ${selectedRepository.name}`"
                    title="Copy repository path"
                    @click="copyValue(`repo:${selectedRepository.id}`, selectedRepoEffectivePath.path)"
                  >
                    <Check v-if="copiedKey === `repo:${selectedRepository.id}`" :size="12" aria-hidden="true" />
                    <Copy v-else :size="12" aria-hidden="true" />
                  </button>
                  <span v-if="selectedRepoEffectivePath.isOverride" class="badge text-bg-info">
                    Personal override
                  </span>
                </div>

                <div v-if="selectedRepoGitHubLinks" class="d-flex flex-wrap gap-2 mt-2 small">
                  <a :href="selectedRepoGitHubLinks.repo" target="_blank" rel="noopener noreferrer" class="btn btn-link btn-sm p-0">
                    GitHub Repo
                  </a>
                  <span aria-hidden="true" class="text-body-secondary">•</span>
                  <a :href="selectedRepoGitHubLinks.pullRequests" target="_blank" rel="noopener noreferrer" class="btn btn-link btn-sm p-0">
                    PRs
                  </a>
                  <span aria-hidden="true" class="text-body-secondary">•</span>
                  <a :href="selectedRepoGitHubLinks.branch" target="_blank" rel="noopener noreferrer" class="btn btn-link btn-sm p-0">
                    Branch
                  </a>
                  <span aria-hidden="true" class="text-body-secondary">•</span>
                  <a :href="selectedRepoGitHubLinks.actions" target="_blank" rel="noopener noreferrer" class="btn btn-link btn-sm p-0">
                    Actions
                  </a>
                </div>
              </div>

              <div class="d-flex flex-wrap gap-1 flex-shrink-0">
                <button
                  type="button"
                  class="btn btn-primary btn-sm py-1 px-2 d-inline-flex align-items-center gap-1"
                  @click="openPrimaryIde(selectedRepository)"
                >
                  <Code2 :size="14" aria-hidden="true" />
                  <span>
                    {{
                      isSupportedIde(selectedRepository.ide)
                        ? `Open in ${formatIdeName(selectedRepository.ide)}`
                        : 'Open IDE...'
                    }}
                  </span>
                </button>
                <button
                  type="button"
                  class="btn btn-outline-secondary btn-sm py-1 px-2 d-inline-flex align-items-center gap-1"
                  title="Choose another IDE or change default IDE"
                  aria-label="Choose IDE or change default"
                  @click="openIdeOptions(selectedRepository)"
                >
                  <SlidersHorizontal :size="13" aria-hidden="true" />
                  <span>IDE Options</span>
                </button>
                <button
                  type="button"
                  class="btn btn-outline-secondary btn-sm py-1 px-2 d-inline-flex align-items-center gap-1"
                  @click="runAction('terminal', { applicationId: store.selectedApp.id, repositoryId: selectedRepository.id })"
                >
                  <Terminal :size="14" aria-hidden="true" />
                  <span>Terminal</span>
                </button>
                <button
                  type="button"
                  class="btn btn-outline-secondary btn-sm py-1 px-2 d-inline-flex align-items-center gap-1"
                  @click="runAction('folder', { applicationId: store.selectedApp.id, repositoryId: selectedRepository.id })"
                >
                  <FolderOpen :size="14" aria-hidden="true" />
                  <span>Folder</span>
                </button>
                <button
                  type="button"
                  class="btn btn-outline-success btn-sm py-1 px-2 d-inline-flex align-items-center gap-1"
                  :disabled="scanningRepoIds[selectedRepository.id]"
                  @click="scanRepo(selectedRepository.id)"
                >
                  <FolderSearch :size="14" aria-hidden="true" />
                  <span>{{ scanningRepoIds[selectedRepository.id] ? 'Scanning...' : 'Scan' }}</span>
                </button>
              </div>
            </div>

            <div v-if="selectedRepository.commands.length > 0" class="mt-2 pt-2 border-top d-flex flex-wrap align-items-center gap-2">
              <span class="small fw-semibold text-body-secondary">Saved Commands:</span>
              <button
                v-for="cmd in selectedRepository.commands"
                :key="cmd.id"
                type="button"
                class="btn btn-success btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                @click="startProjectOrCommand({ repositoryId: selectedRepository.id, commandId: cmd.id })"
              >
                <Play :size="12" aria-hidden="true" />
                <span>{{ cmd.label }}</span>
              </button>
            </div>

            <div v-if="scanResults[selectedRepository.id]" class="mt-3 pt-2 border-top">
              <div class="small fw-semibold mb-1">Discovered Projects</div>
              <div
                v-if="!scanResults[selectedRepository.id].dotNetCheck.isSatisfied && scanResults[selectedRepository.id].dotNetCheck.message"
                class="alert alert-warning py-1 px-2 small mb-2"
              >
                {{ scanResults[selectedRepository.id].dotNetCheck.message }}
              </div>
              <div
                v-if="!scanResults[selectedRepository.id].nodeTool.available"
                class="alert alert-warning py-1 px-2 small mb-2"
              >
                {{ scanResults[selectedRepository.id].nodeTool.note ?? 'Node.js was not found.' }}
              </div>

              <p v-if="scanResults[selectedRepository.id].projects.length === 0" class="small text-body-secondary mb-0">
                No .sln, .csproj, package.json, or .sqlproj files found up to depth 4.
              </p>

              <ul v-else class="list-group list-group-flush small">
                <li
                  v-for="proj in scanResults[selectedRepository.id].projects"
                  :key="proj.filePath"
                  class="list-group-item px-0 py-1 bg-transparent"
                >
                  <div class="d-flex flex-wrap justify-content-between align-items-center gap-2">
                    <div>
                      <strong>{{ proj.name }}</strong>
                      <span class="badge text-bg-light border ms-1">{{ proj.kind }}</span>
                      <div v-if="proj.note" class="text-body-secondary">{{ proj.note }}</div>
                    </div>

                    <div class="d-flex flex-wrap gap-1">
                      <button
                        v-if="proj.kind === 'solution' || proj.kind === 'dotnetFrameworkMvc' || proj.kind === 'dotnetFramework' || proj.kind === 'dotnetLibrary' || proj.kind === 'dotnetTest' || proj.kind === 'dotnetProject'"
                        type="button"
                        class="btn btn-outline-primary btn-sm py-0 px-2"
                        @click="runAction('visualStudio', { applicationId: store.selectedApp.id, repositoryId: selectedRepository.id, projectPath: proj.filePath })"
                      >
                        Open VS
                      </button>
                      <button
                        v-if="proj.canRun && proj.kind !== 'packageJson'"
                        type="button"
                        class="btn btn-success btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                        @click="startProjectOrCommand({ repositoryId: selectedRepository.id, projectPath: proj.filePath })"
                      >
                        <Play :size="12" aria-hidden="true" />
                        <span>Run</span>
                      </button>
                      <template v-if="proj.kind === 'packageJson'">
                        <button
                          v-for="script in proj.scripts"
                          :key="script"
                          type="button"
                          class="btn btn-success btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                          @click="startProjectOrCommand({ repositoryId: selectedRepository.id, projectPath: proj.filePath, scriptName: script })"
                        >
                          <Play :size="12" aria-hidden="true" />
                          <span>{{ proj.packageManager ?? 'npm' }}: {{ script }}</span>
                        </button>
                      </template>
                    </div>
                  </div>
                </li>
              </ul>
            </div>
          </div>
        </template>
      </section>

      <!-- Split Workspace: Environments (Left) + README (Right) -->
      <div
        ref="splitContainerRef"
        class="dc-split-workspace"
        :style="{ '--dc-env-pane-width': `${envWidthPct}%` }"
      >
        <div class="dc-split-left">
          <EnvironmentPanel
            :application="store.selectedApp"
            :environments="store.sortedEnvironments"
            :selected-environment="store.selectedEnvironment"
            :copied-key="copiedKey"
            @select-environment="(envId) => store.selectEnvironment(store.selectedApp!.id, envId)"
            @copy-value="(key, val) => copyValue(key, val)"
            @run-action="(act, payload) => runAction(act, payload)"
          />
        </div>

        <button
          type="button"
          class="dc-split-resizer"
          :class="{ 'is-dragging': isResizing }"
          role="separator"
          aria-orientation="vertical"
          aria-label="Resize environments and README panels"
          :aria-valuenow="envWidthPct"
          aria-valuemin="25"
          aria-valuemax="65"
          title="Drag or use Left/Right arrow keys to resize panels"
          @pointerdown="startResizing"
          @keydown="handleResizerKeydown"
        />

        <div class="dc-split-right">
          <ReadmePanel
            :repository="selectedRepository"
            :effective-path="selectedRepoEffectivePath.path"
            @open-repo-folder="(repoId) => runAction('folder', { applicationId: store.selectedApp!.id, repositoryId: repoId })"
          />
        </div>
      </div>
    </section>

    <ConfirmDialog
      :open="Boolean(prodConfirm?.open)"
      title="Confirm Production Action"
      :message="prodConfirm?.message ?? ''"
      confirm-label="Proceed"
      :danger="true"
      @confirm="confirmProductionAction()"
      @cancel="prodConfirm = null"
    />

    <IdePickerDialog
      :open="ideDialog.open"
      :mode="ideDialog.mode"
      :repository="ideDialogRepo"
      :ide-tools="systemStore.ideTools"
      :configured-ide-name="ideDialogRepo?.ide ? formatIdeName(ideDialogRepo.ide) : ''"
      :configured-ide-note="ideDialogRepo?.ide ? (systemStore.getTool(ideDialogRepo.ide)?.note ?? null) : null"
      :saving="store.saving"
      @launch="handleIdePickerLaunch"
      @save-preference="handleIdePreferenceSave"
      @close="ideDialog.open = false"
    />
  </div>
</template>
