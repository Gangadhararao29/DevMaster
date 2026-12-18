<script setup lang="ts">
import { onMounted, ref } from 'vue';
import {
  Activity,
  ArrowLeftRight,
  CheckCircle2,
  Copy,
  Download,
  FolderGit2,
  FolderOpen,
  History,
  Moon,
  Palette,
  RefreshCw,
  RotateCcw,
  Settings as SettingsIcon,
  Sun,
  Upload,
  Wrench,
  XCircle
} from '@lucide/vue';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import * as configApi from '../api/configApi';
import { formatError, useCompassStore } from '../stores/compassStore';
import { useSystemStore } from '../stores/systemStore';
import type { ToolInfo } from '../types/actions';
import { isCandidateInsideRoot, type DiagnosticsSnapshot, type ImportPreviewResult } from '../types/config';

const store = useCompassStore();
const systemStore = useSystemStore();

const tools = ref<ToolInfo[]>([]);
const toolsLoading = ref(false);
const toolDraftOverrides = ref<Record<string, string>>({});

const rawImportJson = ref('');
const importMerge = ref(false);
const importPreview = ref<ImportPreviewResult | null>(null);
const importError = ref<string | null>(null);
const importBusy = ref(false);
const restoreTarget = ref<string | null>(null);
const restoreDialogOpen = ref(false);
const diagnostics = ref<DiagnosticsSnapshot | null>(null);

onMounted(() => {
  if (!systemStore.health && !systemStore.loading) {
    void systemStore.loadHealth();
  }
  void loadTools();
  void loadDiagnostics();
});

async function loadDiagnostics(): Promise<void> {
  try {
    diagnostics.value = await configApi.getDiagnostics();
  } catch {
    // Non-fatal if diagnostics cannot load immediately.
  }
}

async function copyDiagnostics(): Promise<void> {
  if (!diagnostics.value) return;
  try {
    await navigator.clipboard.writeText(JSON.stringify(diagnostics.value, null, 2));
    store.announce('Diagnostics JSON copied to clipboard.');
  } catch {
    store.announce('Could not copy diagnostics.');
  }
}

async function loadTools(): Promise<void> {
  toolsLoading.value = true;
  try {
    tools.value = await systemStore.loadTools(true);
    if (systemStore.toolsError) {
      importError.value = systemStore.toolsError;
    }
    const map: Record<string, string> = {};
    for (const t of tools.value) {
      map[t.id] = t.overridePath ?? store.state.toolPaths[t.id] ?? '';
    }
    toolDraftOverrides.value = map;
  } catch (err) {
    importError.value = formatError(err, 'Could not detect local tools.');
  } finally {
    toolsLoading.value = false;
  }
}

async function saveToolOverride(toolId: string, path: string): Promise<void> {
  const nextToolPaths = { ...store.state.toolPaths };
  const trimmed = path.trim().replace(/^"|"$/g, '');
  if (trimmed) {
    nextToolPaths[toolId] = trimmed;
  } else {
    delete nextToolPaths[toolId];
  }

  try {
    const saved = await configApi.saveState({
      ...store.state,
      toolPaths: nextToolPaths
    });
    store.state = saved;
    await loadTools();
    store.announce(`Updated path override for ${toolId}.`);
  } catch (err) {
    importError.value = formatError(err, 'Could not save tool path override.');
  }
}

async function handleExport(): Promise<void> {
  importError.value = null;
  try {
    await configApi.downloadExport();
    store.announce('Export downloaded.');
  } catch (err) {
    importError.value = formatError(err, 'Export failed.');
  }
}

async function handleFileSelected(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement;
  const file = input.files?.[0];
  if (!file) return;

  rawImportJson.value = await file.text();
  await runPreview();
}

async function runPreview(): Promise<void> {
  importError.value = null;
  importPreview.value = null;
  if (!rawImportJson.value.trim()) return;

  importBusy.value = true;
  try {
    importPreview.value = await configApi.previewImport(rawImportJson.value, importMerge.value);
  } catch (err) {
    importError.value = formatError(err, 'Could not preview import JSON.');
  } finally {
    importBusy.value = false;
  }
}

async function applyImportNow(): Promise<void> {
  importError.value = null;
  importBusy.value = true;
  try {
    const updated = await configApi.applyImport(rawImportJson.value, store.config.revision, importMerge.value);
    await store.refreshAfterImport(updated);
    importPreview.value = null;
    rawImportJson.value = '';
    await loadDiagnostics();
  } catch (err) {
    importError.value = formatError(err, 'Could not apply import.');
  } finally {
    importBusy.value = false;
  }
}

function promptRestore(fileName: string): void {
  restoreTarget.value = fileName;
  restoreDialogOpen.value = true;
}

async function confirmRestore(): Promise<void> {
  const target = restoreTarget.value;
  restoreDialogOpen.value = false;
  restoreTarget.value = null;
  if (target) {
    await store.recoverLatestBackup(target);
  }
}

async function saveRepoOverride(appRootPath: string, repoId: string, localPath: string): Promise<void> {
  importError.value = null;
  const trimmed = localPath.trim();
  if (trimmed && appRootPath.trim() && !isCandidateInsideRoot(appRootPath, trimmed)) {
    importError.value = `Override path '${trimmed}' must stay inside project root '${appRootPath}'.`;
    return;
  }
  const saved = await store.setRepoPathOverride(repoId, trimmed);
  if (!saved) {
    importError.value = store.error ?? 'Could not save repository path override.';
  }
}

async function browseOverride(appRootPath: string, repoId: string, currentPath: string): Promise<void> {
  try {
    const result = await configApi.pickFolder(currentPath || undefined);
    if (!result.cancelled && result.path) {
      await saveRepoOverride(appRootPath, repoId, result.path);
    }
  } catch (err) {
    importError.value = formatError(err, 'Could not pick folder.');
  }
}

async function selectTheme(theme: 'light' | 'dark'): Promise<void> {
  if (store.state.theme !== theme) {
    await store.toggleTheme();
  }
}
</script>

<template>
  <section class="dc-page-container">
    <header class="dc-page-header">
      <div>
        <h1 class="h4 mb-1 d-flex align-items-center gap-2">
          <SettingsIcon :size="20" aria-hidden="true" class="dc-pane-icon" />
          <span>Settings, Tools, Backups &amp; Transfer</span>
        </h1>
        <p class="small text-body-secondary mb-0">
          Manage appearance, local tool path overrides, repository path overrides, backups, import/export, and diagnostics.
        </p>
      </div>
    </header>

    <div v-if="importError" class="alert alert-danger mb-0" role="alert">
      {{ importError }}
    </div>

    <div class="card">
      <div class="card-body">
        <div class="d-flex flex-wrap justify-content-between align-items-center gap-2 mb-3">
          <h2 class="dc-section-heading">
            <Wrench :size="17" aria-hidden="true" class="dc-pane-icon" />
            <span>Detected Tools &amp; Manual Overrides</span>
          </h2>
          <button
            type="button"
            class="btn btn-outline-primary btn-sm d-inline-flex align-items-center gap-1"
            :disabled="toolsLoading"
            @click="loadTools()"
          >
            <RefreshCw :size="14" :class="{ 'dc-spin': toolsLoading }" aria-hidden="true" />
            <span>Re-detect</span>
          </button>
        </div>

        <div class="table-responsive">
          <table class="table table-sm align-middle mb-0">
            <thead>
              <tr>
                <th scope="col">Tool</th>
                <th scope="col">Status</th>
                <th scope="col">Version / Note</th>
                <th scope="col">Resolved or Override Path</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="t in tools" :key="t.id">
                <td class="fw-semibold">{{ t.displayName }}</td>
                <td>
                  <span
                    class="badge d-inline-flex align-items-center gap-1"
                    :class="t.available ? 'text-bg-success' : 'text-bg-secondary'"
                  >
                    <CheckCircle2 v-if="t.available" :size="12" aria-hidden="true" />
                    <XCircle v-else :size="12" aria-hidden="true" />
                    <span>{{ t.available ? 'Available' : 'Missing' }}</span>
                  </span>
                </td>
                <td class="small">
                  <span v-if="t.version">{{ t.version }}</span>
                  <span v-if="t.note" class="text-body-secondary d-block">{{ t.note }}</span>
                </td>
                <td>
                  <div class="input-group input-group-sm">
                    <input
                      v-model="toolDraftOverrides[t.id]"
                      type="text"
                      class="form-control"
                      :aria-label="`Manual path override for ${t.displayName}`"
                      :placeholder="t.resolvedPath ?? 'Enter executable path override...'"
                    />
                    <button type="button" class="btn btn-outline-primary" @click="saveToolOverride(t.id, toolDraftOverrides[t.id] ?? '')">
                      Save
                    </button>
                    <button
                      v-if="t.overridePath"
                      type="button"
                      class="btn btn-outline-danger"
                      @click="saveToolOverride(t.id, '')"
                    >
                      Clear
                    </button>
                  </div>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>
    </div>

    <div class="row g-3">
      <div class="col-lg-6 d-flex flex-column gap-3">
        <div class="card">
          <div class="card-body">
            <h2 class="dc-section-heading mb-3">
              <Palette :size="17" aria-hidden="true" class="dc-pane-icon" />
              <span>Appearance</span>
            </h2>
            <div class="d-flex gap-2" role="radiogroup" aria-label="Theme selection">
              <button
                type="button"
                role="radio"
                class="dc-theme-choice"
                :class="{ 'is-selected': store.state.theme === 'light' }"
                :aria-checked="store.state.theme === 'light'"
                @click="selectTheme('light')"
              >
                <Sun :size="17" aria-hidden="true" />
                <span>
                  <span class="d-block small fw-semibold">Light Theme</span>
                  <span class="d-block small text-body-secondary">Crisp high-contrast daylight</span>
                </span>
              </button>
              <button
                type="button"
                role="radio"
                class="dc-theme-choice"
                :class="{ 'is-selected': store.state.theme === 'dark' }"
                :aria-checked="store.state.theme === 'dark'"
                @click="selectTheme('dark')"
              >
                <Moon :size="17" aria-hidden="true" />
                <span>
                  <span class="d-block small fw-semibold">Dark Theme</span>
                  <span class="d-block small text-body-secondary">Layered charcoal surfaces</span>
                </span>
              </button>
            </div>
          </div>
        </div>

        <div class="card">
          <div class="card-body">
            <h2 class="dc-section-heading mb-2">
              <FolderGit2 :size="17" aria-hidden="true" class="dc-pane-icon" />
              <span>Personal Repository Path Overrides</span>
            </h2>
            <p class="small text-body-secondary">
              Overrides are saved locally in <code>state.json</code> and do not affect shared <code>config.json</code> exports.
            </p>
            <p v-if="store.applications.length === 0" class="small text-body-secondary mb-0">
              No repositories configured yet.
            </p>
            <div v-for="app in store.applications" :key="`ov-${app.id}`" class="mb-3">
              <div v-for="repo in app.repositories" :key="repo.id" class="mb-2">
                <label :for="`ov-input-${repo.id}`" class="form-label small mb-1">
                  {{ app.name }} — {{ repo.name }}
                </label>
                <div class="input-group input-group-sm">
                  <input
                    :id="`ov-input-${repo.id}`"
                    type="text"
                    class="form-control"
                    :placeholder="repo.localPath || 'No shared path'"
                    :value="store.state.localRepositoryPathOverrides[repo.id] ?? ''"
                    @change="(e) => saveRepoOverride(app.rootPath, repo.id, (e.target as HTMLInputElement).value)"
                  />
                  <button
                    type="button"
                    class="btn btn-outline-secondary"
                    @click="browseOverride(app.rootPath, repo.id, store.effectiveRepoPath(repo, app.rootPath).path)"
                  >
                    <FolderOpen :size="14" aria-hidden="true" />
                  </button>
                  <button
                    v-if="store.state.localRepositoryPathOverrides[repo.id]"
                    type="button"
                    class="btn btn-outline-danger"
                    @click="saveRepoOverride(app.rootPath, repo.id, '')"
                  >
                    Clear
                  </button>
                </div>
                <div
                  v-if="app.rootPath && store.state.localRepositoryPathOverrides[repo.id] && !isCandidateInsideRoot(app.rootPath, store.state.localRepositoryPathOverrides[repo.id])"
                  class="text-danger small mt-1"
                >
                  Override path must stay inside project root '{{ app.rootPath }}'.
                </div>
              </div>
            </div>
          </div>
        </div>

        <div class="card">
          <div class="card-body">
            <div class="d-flex justify-content-between align-items-center mb-3">
              <h2 class="dc-section-heading">
                <Activity :size="17" aria-hidden="true" class="dc-pane-icon" />
                <span>Diagnostics</span>
              </h2>
              <div class="d-flex gap-2">
                <button type="button" class="btn btn-outline-secondary btn-sm" @click="loadDiagnostics()">
                  Refresh
                </button>
                <button
                  v-if="diagnostics"
                  type="button"
                  class="btn btn-outline-primary btn-sm d-inline-flex align-items-center gap-1"
                  @click="copyDiagnostics()"
                >
                  <Copy :size="14" aria-hidden="true" />
                  <span>Copy JSON</span>
                </button>
              </div>
            </div>
            <dl v-if="diagnostics" class="row small mb-2">
              <dt class="col-sm-4 text-body-secondary">Version</dt>
              <dd class="col-sm-8">{{ diagnostics.appVersion }} ({{ diagnostics.milestone }})</dd>
              <dt class="col-sm-4 text-body-secondary">Runtime / OS</dt>
              <dd class="col-sm-8">{{ diagnostics.runtimeDescription }} • {{ diagnostics.osDescription }}</dd>
              <dt class="col-sm-4 text-body-secondary">Loopback Port</dt>
              <dd class="col-sm-8"><code>127.0.0.1:{{ diagnostics.port ?? 'N/A' }}</code></dd>
              <dt class="col-sm-4 text-body-secondary">Data Folder</dt>
              <dd class="col-sm-8 text-break"><code>{{ diagnostics.dataDirectory }}</code></dd>
              <dt class="col-sm-4 text-body-secondary">Logs Folder</dt>
              <dd class="col-sm-8 text-break"><code>{{ diagnostics.logsDirectory }}</code></dd>
              <dt class="col-sm-4 text-body-secondary">Config / Backups</dt>
              <dd class="col-sm-8">
                Revision {{ diagnostics.configRevision ?? 'N/A' }} • {{ diagnostics.applicationCount }} app(s) • {{ diagnostics.backupCount }} backup(s)
              </dd>
            </dl>
            <div v-if="diagnostics && diagnostics.recentLogLines.length > 0">
              <div class="small fw-semibold mb-1">Latest Log ({{ diagnostics.latestLogFile }})</div>
              <pre class="p-2 rounded bg-body-tertiary border small mb-0 overflow-auto" style="max-block-size: 12rem">{{ diagnostics.recentLogLines.join('\n') }}</pre>
            </div>
          </div>
        </div>
      </div>

      <div class="col-lg-6 d-flex flex-column gap-3">
        <div class="card">
          <div class="card-body">
            <h2 class="dc-section-heading mb-3">
              <ArrowLeftRight :size="17" aria-hidden="true" class="dc-pane-icon" />
              <span>Import &amp; Export Configuration</span>
            </h2>
            <div class="mb-3">
              <button type="button" class="btn btn-outline-primary btn-sm d-inline-flex align-items-center gap-1" @click="handleExport()">
                <Download :size="15" aria-hidden="true" />
                <span>Export Shareable config.json</span>
              </button>
            </div>

            <div class="mb-2">
              <label for="import-file-input" class="form-label small">
                Choose a <code>config.json</code> or prototype <code>apps.json</code> file to preview &amp; import
              </label>
              <input
                id="import-file-input"
                type="file"
                accept=".json,application/json"
                class="form-control form-control-sm"
                @change="handleFileSelected"
              />
            </div>

            <div class="form-check mb-2">
              <input
                id="import-merge-check"
                v-model="importMerge"
                type="checkbox"
                class="form-check-input"
                @change="runPreview()"
              />
              <label for="import-merge-check" class="form-check-label small">
                Merge with existing applications instead of replacing all
              </label>
            </div>

            <div v-if="importPreview" class="border rounded p-3 mt-3 bg-body-tertiary">
              <h3 class="h6 mb-2">Import Preview</h3>
              <div v-if="!importPreview.isValid" class="text-danger small">
                <p class="mb-1 fw-semibold">Validation failed:</p>
                <ul class="mb-0">
                  <li v-for="err in importPreview.errors" :key="err">{{ err }}</li>
                </ul>
              </div>
              <div v-else>
                <ul class="small mb-2">
                  <li>Added applications: <strong>{{ importPreview.addedApplications.length }}</strong> ({{ importPreview.addedApplications.join(', ') || 'none' }})</li>
                  <li>Updated applications: <strong>{{ importPreview.updatedApplications.length }}</strong> ({{ importPreview.updatedApplications.join(', ') || 'none' }})</li>
                  <li>Unchanged applications: <strong>{{ importPreview.unchangedCount }}</strong></li>
                </ul>
                <p v-for="w in importPreview.warnings" :key="w" class="small text-warning-emphasis mb-2">
                  {{ w }}
                </p>
                <button
                  type="button"
                  class="btn btn-primary btn-sm d-inline-flex align-items-center gap-1"
                  :disabled="importBusy"
                  @click="applyImportNow()"
                >
                  <Upload :size="15" aria-hidden="true" />
                  <span>{{ importBusy ? 'Importing...' : 'Apply Import' }}</span>
                </button>
              </div>
            </div>
          </div>
        </div>

        <div class="card">
          <div class="card-body">
            <h2 class="dc-section-heading mb-3">
              <History :size="17" aria-hidden="true" class="dc-pane-icon" />
              <span>Config Backups (Latest 10)</span>
            </h2>
            <p v-if="store.backups.length === 0" class="small text-body-secondary mb-0">
              No backups created yet. Backups are created automatically before every change.
            </p>
            <ul v-else class="list-group list-group-flush">
              <li
                v-for="b in store.backups"
                :key="b.fileName"
                class="list-group-item px-0 d-flex align-items-center justify-content-between gap-2"
              >
                <div class="small">
                  <code class="d-block">{{ b.fileName }}</code>
                  <span class="text-body-secondary">{{ new Date(b.createdAtUtc).toLocaleString() }} • {{ b.sizeBytes }} bytes</span>
                </div>
                <button
                  type="button"
                  class="btn btn-outline-secondary btn-sm d-inline-flex align-items-center gap-1"
                  :disabled="store.saving"
                  @click="promptRestore(b.fileName)"
                >
                  <RotateCcw :size="14" aria-hidden="true" />
                  <span>Restore</span>
                </button>
              </li>
            </ul>
          </div>
        </div>
      </div>
    </div>

    <ConfirmDialog
      :open="restoreDialogOpen"
      title="Restore Backup"
      :message="`Restore configuration from '${restoreTarget}'? Any current config.json will be preserved before restoring.`"
      confirm-label="Restore"
      @confirm="confirmRestore()"
      @cancel="restoreDialogOpen = false"
    />
  </section>
</template>
