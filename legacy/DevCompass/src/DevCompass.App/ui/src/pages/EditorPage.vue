<script setup lang="ts">
import { computed, nextTick, onMounted, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import {
  AlertCircle,
  ChevronDown,
  ChevronRight,
  Folder,
  FolderGit2,
  FolderOpen,
  FolderSearch,
  Layers,
  Pencil,
  Plus,
  Save,
  Trash2
} from '@lucide/vue';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import * as actionsApi from '../api/actionsApi';
import * as configApi from '../api/configApi';
import { formatError, useCompassStore } from '../stores/compassStore';
import { SUPPORTED_IDE_IDS, useSystemStore } from '../stores/systemStore';
import {
  createGuid,
  isCandidateInsideRoot,
  isSafeHttpUrl,
  isWindowsAbsolutePath,
  resolvePathUnderRoot,
  RESOURCE_FIELD_TEMPLATES,
  type ApplicationRecord,
  type EnvironmentRecord,
  type ProjectFolderRecord,
  type RepositoryRecord,
  type ResourceKind,
  type ResourceRecord
} from '../types/config';

const store = useCompassStore();
const systemStore = useSystemStore();
const route = useRoute();
const router = useRouter();

onMounted(() => {
  void systemStore.loadTools();
});

function isSupportedIde(ide: string | undefined | null): boolean {
  return Boolean(ide && (SUPPORTED_IDE_IDS as readonly string[]).includes(ide));
}

function ideAvailabilitySuffix(ide: string): string {
  if (!systemStore.toolsLoaded) return '';
  const tool = systemStore.getTool(ide);
  return tool?.available ? ' (Available)' : ' (Unavailable)';
}

function isConfiguredIdeUnavailable(ide: string | undefined | null): boolean {
  if (!systemStore.toolsLoaded || !isSupportedIde(ide)) return false;
  return !systemStore.getTool(ide!)?.available;
}

const isNewMode = ref(true);
const hadRootPath = ref(false);
const draft = ref<ApplicationRecord>(createBlankApp());
const tagsText = ref('');
const validationErrors = ref<string[]>([]);
const saveError = ref<string | null>(null);
const discoveryMessage = ref<{ type: 'success' | 'info' | 'warning'; text: string } | null>(null);
const discovering = ref(false);
const conflictOccurred = ref(false);
const deleteDialogOpen = ref(false);
const errorSummaryRef = ref<HTMLDivElement | null>(null);
const customFieldKey = ref<Record<string, string>>({});
const customFieldVal = ref<Record<string, string>>({});

type EditorSection = 'details' | 'repositories' | 'folders' | 'environments';
const activeSection = ref<EditorSection>('details');
const collapsedRepoIds = ref<Record<string, boolean>>({});
const activeEnvId = ref<string>('');

function toggleRepoCollapsed(repoId: string): void {
  collapsedRepoIds.value[repoId] = !collapsedRepoIds.value[repoId];
}

watch(
  () => draft.value.environments.map((e) => e.id).join(','),
  () => {
    const envs = draft.value.environments;
    if (envs.length > 0 && !envs.some((e) => e.id === activeEnvId.value)) {
      activeEnvId.value = envs[0].id;
    }
  },
  { immediate: true }
);

function createBlankApp(): ApplicationRecord {
  return {
    id: createGuid(),
    name: '',
    description: '',
    tags: [],
    notes: '',
    rootPath: '',
    repositories: [],
    folders: [],
    environments: [
      { id: createGuid(), name: 'DEV', order: 1, isProduction: false, resources: [] },
      { id: createGuid(), name: 'QA', order: 2, isProduction: false, resources: [] },
      { id: createGuid(), name: 'PROD', order: 3, isProduction: true, resources: [] }
    ]
  };
}

function loadFromSelection(): void {
  validationErrors.value = [];
  saveError.value = null;
  discoveryMessage.value = null;
  conflictOccurred.value = false;

  const queryNew = route.query.new === '1';
  const queryAppId = typeof route.query.appId === 'string' ? route.query.appId : null;

  if (queryNew) {
    isNewMode.value = true;
    hadRootPath.value = false;
    draft.value = createBlankApp();
    tagsText.value = '';
    return;
  }

  const targetId = queryAppId ?? store.selectedAppId;
  const existing = targetId ? store.applications.find((a) => a.id === targetId) : undefined;
  if (existing) {
    isNewMode.value = false;
    const cloned = JSON.parse(JSON.stringify(existing)) as ApplicationRecord;
    cloned.rootPath = cloned.rootPath ?? '';
    cloned.folders = cloned.folders ?? [];
    hadRootPath.value = Boolean(cloned.rootPath.trim());
    draft.value = cloned;
    tagsText.value = existing.tags.join(', ');
  } else {
    isNewMode.value = true;
    hadRootPath.value = false;
    draft.value = createBlankApp();
    tagsText.value = '';
  }
}

watch(
  [() => route.query.appId, () => route.query.new, () => store.applications.length],
  () => {
    loadFromSelection();
  },
  { immediate: true }
);

const rootPathRequired = computed(() => isNewMode.value || hadRootPath.value);

const appNameError = computed(() => {
  if (!draft.value.name.trim()) return 'Project name is required.';
  const duplicate = store.applications.some(
    (a) =>
      a.id !== draft.value.id &&
      a.name.trim().toLowerCase() === draft.value.name.trim().toLowerCase()
  );
  return duplicate ? 'A project with this name already exists.' : null;
});

function startNew(): void {
  void router.push('/editor?new=1');
}

function switchToApp(appId: string): void {
  void router.push(`/editor?appId=${encodeURIComponent(appId)}`);
}

async function browseProjectRoot(): Promise<void> {
  try {
    const result = await configApi.pickFolder(draft.value.rootPath || undefined);
    if (!result.cancelled && result.path) {
      draft.value.rootPath = result.path;
      if (!draft.value.name.trim()) {
        const parts = result.path.replace(/[\\/]+$/, '').split(/[\\/]/);
        const leaf = parts[parts.length - 1];
        if (leaf) draft.value.name = leaf;
      }
    }
  } catch (err) {
    saveError.value = formatError(err, 'Could not open folder picker.');
  }
}

async function discoverFromRoot(): Promise<void> {
  const root = draft.value.rootPath.trim();
  if (!root) {
    saveError.value = 'Select a project root folder before running discovery.';
    return;
  }

  saveError.value = null;
  discoveryMessage.value = null;
  discovering.value = true;
  try {
    const res = await actionsApi.discoverProjectRoot(root, draft.value.name.trim() || undefined, false);
    const result = res.discovery;
    draft.value.rootPath = result.rootPath;
    if (!draft.value.name.trim()) {
      draft.value.name = result.suggestedProjectName;
    }

    const existingRepoPaths = new Set(
      draft.value.repositories.map((r) => resolvePathUnderRoot(result.rootPath, r.localPath).toLowerCase())
    );
    let addedRepos = 0;
    for (const dRepo of result.repositories) {
      const normalized = dRepo.localPath.replace(/[\\/]+$/, '').toLowerCase();
      if (!existingRepoPaths.has(normalized)) {
        draft.value.repositories.push({
          id: createGuid(),
          name: dRepo.name,
          type: dRepo.suggestedType,
          gitHubUrl: dRepo.gitHubUrl,
          defaultBranch: dRepo.defaultBranch,
          localPath: dRepo.localPath,
          ide: dRepo.suggestedIde,
          commands: []
        });
        existingRepoPaths.add(normalized);
        addedRepos++;
      }
    }

    const existingFolderPaths = new Set(
      draft.value.folders.map((f) => resolvePathUnderRoot(result.rootPath, f.localPath).toLowerCase())
    );
    let addedFolders = 0;
    for (const dFolder of result.folders) {
      const normalized = dFolder.localPath.replace(/[\\/]+$/, '').toLowerCase();
      if (!existingFolderPaths.has(normalized)) {
        draft.value.folders.push({
          id: createGuid(),
          name: dFolder.name,
          localPath: dFolder.localPath,
          kind: dFolder.kind,
          notes: ''
        });
        existingFolderPaths.add(normalized);
        addedFolders++;
      }
    }

    if (addedRepos === 0 && addedFolders === 0) {
      discoveryMessage.value = {
        type: 'info',
        text: `Scanned '${result.rootPath}': all ${result.repositories.length} repository/repositories and ${result.folders.length} folder(s) are already in this project.`
      };
    } else {
      discoveryMessage.value = {
        type: 'success',
        text: `Added ${addedRepos} repository/repositories and ${addedFolders} project folder(s) from '${result.rootPath}'.`
      };
    }
  } catch (err) {
    saveError.value = formatError(err, 'Project discovery failed.');
  } finally {
    discovering.value = false;
  }
}

function addRepository(): void {
  const newRepo: RepositoryRecord = {
    id: createGuid(),
    name: '',
    type: '',
    gitHubUrl: '',
    defaultBranch: '',
    localPath: '',
    ide: '',
    commands: []
  };
  draft.value.repositories.push(newRepo);
  collapsedRepoIds.value[newRepo.id] = false;
  activeSection.value = 'repositories';
}

function removeRepository(index: number): void {
  draft.value.repositories.splice(index, 1);
}

async function browseRepoFolder(repo: RepositoryRecord): Promise<void> {
  try {
    const initial = repo.localPath
      ? resolvePathUnderRoot(draft.value.rootPath, repo.localPath)
      : draft.value.rootPath || undefined;
    const result = await configApi.pickFolder(initial);
    if (!result.cancelled && result.path) {
      if (draft.value.rootPath.trim() && !isCandidateInsideRoot(draft.value.rootPath, result.path)) {
        saveError.value = `Selected folder '${result.path}' is outside the project root '${draft.value.rootPath}'.`;
        return;
      }
      saveError.value = null;
      repo.localPath = result.path;
      if (!repo.name.trim()) {
        const parts = result.path.replace(/[\\/]+$/, '').split(/[\\/]/);
        const leaf = parts[parts.length - 1];
        if (leaf) repo.name = leaf;
      }
    }
  } catch (err) {
    saveError.value = formatError(err, 'Could not open folder picker.');
  }
}

function addProjectFolder(): void {
  const folder: ProjectFolderRecord = {
    id: createGuid(),
    name: '',
    localPath: '',
    kind: 'folder',
    notes: ''
  };
  draft.value.folders.push(folder);
}

function removeProjectFolder(index: number): void {
  draft.value.folders.splice(index, 1);
}

async function browseProjectFolder(folder: ProjectFolderRecord): Promise<void> {
  try {
    const initial = folder.localPath
      ? resolvePathUnderRoot(draft.value.rootPath, folder.localPath)
      : draft.value.rootPath || undefined;
    const result = await configApi.pickFolder(initial);
    if (!result.cancelled && result.path) {
      if (draft.value.rootPath.trim() && !isCandidateInsideRoot(draft.value.rootPath, result.path)) {
        saveError.value = `Selected folder '${result.path}' is outside the project root '${draft.value.rootPath}'.`;
        return;
      }
      saveError.value = null;
      folder.localPath = result.path;
      if (!folder.name.trim()) {
        const parts = result.path.replace(/[\\/]+$/, '').split(/[\\/]/);
        const leaf = parts[parts.length - 1];
        if (leaf) folder.name = leaf;
      }
    }
  } catch (err) {
    saveError.value = formatError(err, 'Could not open folder picker.');
  }
}

function addCommand(repo: RepositoryRecord): void {
  const isUi = repo.type === 'ui' || repo.type === 'frontend';
  repo.commands.push({
    id: createGuid(),
    label: 'Run',
    executable: isUi ? 'npm' : 'dotnet',
    arguments: isUi ? ['run', 'dev'] : ['run'],
    workingDirectory: ''
  });
}

function addEnvironment(): void {
  const nextOrder = draft.value.environments.length + 1;
  const newEnv: EnvironmentRecord = {
    id: createGuid(),
    name: `ENV${nextOrder}`,
    order: nextOrder,
    isProduction: false,
    resources: []
  };
  draft.value.environments.push(newEnv);
  activeEnvId.value = newEnv.id;
}

function removeEnvironment(index: number): void {
  draft.value.environments.splice(index, 1);
}

function addResource(env: EnvironmentRecord, kind: ResourceKind): void {
  const fields: Record<string, string> = {};
  for (const key of RESOURCE_FIELD_TEMPLATES[kind]) {
    fields[key] = '';
  }
  env.resources.push({
    id: createGuid(),
    kind,
    label: kind === 'other' ? 'Custom item' : `${kind.toUpperCase()} resource`,
    fields,
    notes: ''
  });
}

function removeResource(env: EnvironmentRecord, index: number): void {
  env.resources.splice(index, 1);
}

function changeResourceKind(res: ResourceRecord, nextKind: ResourceKind): void {
  res.kind = nextKind;
  for (const key of RESOURCE_FIELD_TEMPLATES[nextKind]) {
    if (!(key in res.fields)) {
      res.fields[key] = '';
    }
  }
}

function isSecretFieldName(rawKey: string): boolean {
  const tokens = rawKey
    .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
    .replace(/([A-Z]+)([A-Z][a-z])/g, '$1 $2')
    .toLowerCase()
    .split(/[^a-z0-9]+/)
    .filter(Boolean);
  if (tokens.length === 0) return false;
  const compact = tokens.join('');
  const exact = new Set([
    'password', 'passwd', 'pwd', 'pass', 'passphrase',
    'secret', 'secrets', 'clientsecret', 'appsecret', 'webhooksecret', 'sharedsecret', 'signingsecret',
    'token', 'accesstoken', 'refreshtoken', 'idtoken', 'authtoken', 'bearertoken', 'sastoken',
    'pat', 'personalaccesstoken', 'oauthtoken', 'jwt', 'sessiontoken',
    'apikey', 'xapikey', 'subscriptionkey', 'masterkey', 'secretkey', 'signingkey',
    'encryptionkey', 'privatekey', 'sshkey', 'pgpkey', 'rsakey', 'clientkey', 'accesskey',
    'connectionstring', 'connstring', 'connstr', 'dbconnectionstring', 'sqlconnectionstring',
    'credential', 'credentials', 'clientcredentials'
  ]);
  if (exact.has(compact)) return true;
  const single = new Set(['password', 'passwd', 'pwd', 'pass', 'passphrase', 'secret', 'secrets', 'token', 'tokens', 'credential', 'credentials', 'jwt', 'pat']);
  if (tokens.some((t) => single.has(t))) return true;
  const pairs = new Set([
    'api_key', 'private_key', 'secret_key', 'signing_key', 'encryption_key', 'master_key',
    'ssh_key', 'pgp_key', 'rsa_key', 'client_key', 'access_key', 'subscription_key', 'account_key',
    'connection_string', 'conn_str', 'conn_string', 'client_secret', 'access_token', 'refresh_token',
    'auth_token', 'bearer_token', 'sas_token', 'id_token', 'oauth_token'
  ]);
  for (let i = 0; i < tokens.length - 1; i++) {
    if (pairs.has(`${tokens[i]}_${tokens[i + 1]}`)) return true;
  }
  return false;
}

function addCustomField(res: ResourceRecord): void {
  const key = (customFieldKey.value[res.id] ?? '').trim();
  const val = (customFieldVal.value[res.id] ?? '').trim();
  if (!key) return;
  if (isSecretFieldName(key)) {
    saveError.value = `Field '${key}' cannot be stored in DevCompass config.json because it looks like a secret or credential.`;
    return;
  }
  saveError.value = null;
  res.fields[key] = val;
  customFieldKey.value[res.id] = '';
  customFieldVal.value[res.id] = '';
}

function removeField(res: ResourceRecord, key: string): void {
  delete res.fields[key];
}

function validateForm(): string[] {
  const errors: string[] = [];
  if (appNameError.value) {
    errors.push(appNameError.value);
  }

  const root = draft.value.rootPath.trim();
  if (rootPathRequired.value && !root) {
    errors.push('Project root folder is required.');
  }

  for (const repo of draft.value.repositories) {
    const repoLabel = repo.name.trim() || 'unnamed';
    if (!repo.name.trim()) {
      errors.push('Every repository must have a name.');
    }
    if (!repo.localPath.trim()) {
      errors.push(`Repository "${repoLabel}" must have a local folder path.`);
    } else if (root && !isCandidateInsideRoot(root, repo.localPath)) {
      errors.push(`Repository "${repoLabel}" path must stay inside the project root folder.`);
    } else if (!root && !isWindowsAbsolutePath(repo.localPath)) {
      errors.push(`Repository "${repoLabel}" local folder path must be a fully qualified path when project root folder is not set.`);
    }

    if (repo.gitHubUrl.trim() && !isSafeHttpUrl(repo.gitHubUrl)) {
      errors.push(`Repository "${repoLabel}" GitHub URL must use http or https.`);
    }

    const repoRoot = root && repo.localPath.trim()
      ? resolvePathUnderRoot(root, repo.localPath)
      : repo.localPath.trim();

    for (const cmd of repo.commands) {
      if (!cmd.label.trim()) {
        errors.push(`Command in repository "${repoLabel}" requires a label.`);
      }
      if (cmd.workingDirectory.trim() && repoRoot && !isCandidateInsideRoot(repoRoot, cmd.workingDirectory)) {
        errors.push(`Command "${cmd.label || 'unnamed'}" working directory must stay inside repository "${repoLabel}".`);
      }
    }
  }

  for (const folder of draft.value.folders) {
    const folderLabel = folder.name.trim() || 'unnamed';
    if (!folder.name.trim()) {
      errors.push('Every project folder must have a name.');
    }
    if (!folder.localPath.trim()) {
      errors.push(`Project folder "${folderLabel}" must have a local folder path.`);
    } else if (root && !isCandidateInsideRoot(root, folder.localPath)) {
      errors.push(`Project folder "${folderLabel}" path must stay inside the project root folder.`);
    } else if (!root && !isWindowsAbsolutePath(folder.localPath)) {
      errors.push(`Project folder "${folderLabel}" local folder path must be a fully qualified path when project root folder is not set.`);
    }
  }

  const seenEnvs = new Set<string>();
  for (const env of draft.value.environments) {
    const envName = env.name.trim();
    if (!envName) {
      errors.push('Every environment must have a name.');
    } else if (seenEnvs.has(envName.toLowerCase())) {
      errors.push(`Duplicate environment name "${envName}".`);
    } else {
      seenEnvs.add(envName.toLowerCase());
    }

    for (const res of env.resources) {
      if (!res.label.trim()) {
        errors.push(`Resource in "${envName || 'environment'}" requires a label.`);
      }
      for (const fieldKey of Object.keys(res.fields)) {
        if (isSecretFieldName(fieldKey)) {
          errors.push(`Resource "${res.label || 'unnamed'}" cannot store secret field "${fieldKey}" in config.json.`);
        }
      }
      if (res.kind === 'url' && res.fields.url?.trim() && !isSafeHttpUrl(res.fields.url)) {
        errors.push(`Resource "${res.label}" URL must start with http:// or https://.`);
      }
      if (res.kind === 'cloud' && res.fields.portalUrl?.trim() && !isSafeHttpUrl(res.fields.portalUrl)) {
        errors.push(`Resource "${res.label}" Portal URL must start with http:// or https://.`);
      }
    }
  }

  return errors;
}

async function handleSubmit(): Promise<void> {
  saveError.value = null;
  conflictOccurred.value = false;

  const errors = validateForm();
  validationErrors.value = errors;
  if (errors.length > 0) {
    for (const r of draft.value.repositories) {
      collapsedRepoIds.value[r.id] = false;
    }
    await nextTick();
    errorSummaryRef.value?.focus();
    return;
  }

  const payload: ApplicationRecord = {
    ...draft.value,
    name: draft.value.name.trim(),
    description: draft.value.description.trim(),
    notes: draft.value.notes.trim(),
    rootPath: draft.value.rootPath.trim(),
    tags: tagsText.value
      .split(',')
      .map((t) => t.trim())
      .filter(Boolean)
  };

  try {
    const saved = await store.saveApplication(payload, isNewMode.value);
    isNewMode.value = false;
    await router.push('/');
    void saved;
  } catch (err) {
    const msg = formatError(err, 'Failed to save project.');
    saveError.value = msg;
    if (msg.toLowerCase().includes('conflict')) {
      conflictOccurred.value = true;
    }
  }
}

async function confirmDelete(): Promise<void> {
  deleteDialogOpen.value = false;
  try {
    await store.removeApplication(draft.value.id);
    await router.push('/');
  } catch (err) {
    saveError.value = formatError(err, 'Failed to delete project.');
  }
}

async function reloadAfterConflict(): Promise<void> {
  await store.loadAll();
  loadFromSelection();
}
</script>

<template>
  <section class="dc-page-container">
    <header class="dc-page-header">
      <div>
        <h1 class="h4 mb-1 d-flex align-items-center gap-2">
          <Pencil :size="20" aria-hidden="true" class="dc-pane-icon" />
          <span>{{ isNewMode ? 'New Workspace' : `Edit Workspace: ${draft.name || 'Project'}` }}</span>
        </h1>
        <p class="small text-body-secondary mb-0">
          Configure project metadata, repositories under the project root, extra folders, and environment resources.
        </p>
      </div>

      <div class="d-flex flex-wrap align-items-center gap-2">
        <label for="editor-app-select" class="visually-hidden">Select project to edit</label>
        <select
          id="editor-app-select"
          class="form-select form-select-sm"
          style="inline-size: auto"
          :value="isNewMode ? '' : draft.id"
          @change="(e) => { const v = (e.target as HTMLSelectElement).value; if (v) switchToApp(v); }"
        >
          <option value="" disabled>Select existing workspace...</option>
          <option v-for="app in store.applications" :key="app.id" :value="app.id">
            {{ app.name }}
          </option>
        </select>

        <button type="button" class="btn btn-outline-primary btn-sm d-inline-flex align-items-center gap-1" @click="startNew()">
          <Plus :size="15" aria-hidden="true" />
          <span>New Workspace</span>
        </button>
      </div>
    </header>

    <div
      v-if="validationErrors.length > 0"
      ref="errorSummaryRef"
      tabindex="-1"
      class="alert alert-danger mb-0"
      role="alert"
    >
      <h2 class="h6 mb-2 d-flex align-items-center gap-2">
        <AlertCircle :size="16" aria-hidden="true" />
        <span>Please fix the following before saving:</span>
      </h2>
      <ul class="mb-0 small">
        <li v-for="err in validationErrors" :key="err">{{ err }}</li>
      </ul>
    </div>

    <div v-if="saveError" class="alert alert-danger d-flex flex-wrap justify-content-between align-items-center gap-2 mb-0" role="alert">
      <span>{{ saveError }}</span>
      <button v-if="conflictOccurred" type="button" class="btn btn-light btn-sm" @click="reloadAfterConflict()">
        Reload Latest Config
      </button>
    </div>

    <div v-if="discoveryMessage" class="alert mb-0" :class="`alert-${discoveryMessage.type}`" role="status">
      {{ discoveryMessage.text }}
    </div>

    <form novalidate class="d-flex flex-column gap-3" @submit.prevent="handleSubmit">
      <div role="tablist" aria-label="Editor sections" class="dc-repo-tablist">
        <button
          type="button"
          role="tab"
          class="dc-repo-tab"
          :class="{ 'is-selected': activeSection === 'details' }"
          :aria-selected="activeSection === 'details'"
          @click="activeSection = 'details'"
        >
          <Pencil :size="14" aria-hidden="true" />
          <span>Project Details</span>
        </button>
        <button
          type="button"
          role="tab"
          class="dc-repo-tab"
          :class="{ 'is-selected': activeSection === 'repositories' }"
          :aria-selected="activeSection === 'repositories'"
          @click="activeSection = 'repositories'"
        >
          <FolderGit2 :size="14" aria-hidden="true" />
          <span>Repositories</span>
          <span class="badge dc-count-badge">{{ draft.repositories.length }}</span>
        </button>
        <button
          type="button"
          role="tab"
          class="dc-repo-tab"
          :class="{ 'is-selected': activeSection === 'folders' }"
          :aria-selected="activeSection === 'folders'"
          @click="activeSection = 'folders'"
        >
          <Folder :size="14" aria-hidden="true" />
          <span>Project Folders</span>
          <span class="badge dc-count-badge">{{ draft.folders.length }}</span>
        </button>
        <button
          type="button"
          role="tab"
          class="dc-repo-tab"
          :class="{ 'is-selected': activeSection === 'environments' }"
          :aria-selected="activeSection === 'environments'"
          @click="activeSection = 'environments'"
        >
          <Layers :size="14" aria-hidden="true" />
          <span>Environments &amp; Resources</span>
          <span class="badge dc-count-badge">{{ draft.environments.length }}</span>
        </button>
      </div>

      <div v-show="activeSection === 'details'" class="card">
        <div class="card-body">
          <h2 class="dc-section-heading mb-3">Project Details</h2>
          <div class="row g-3">
            <div class="col-md-6">
              <label for="app-name" class="form-label small fw-semibold">Project Name <span class="text-danger" aria-hidden="true">*</span></label>
              <input
                id="app-name"
                v-model="draft.name"
                type="text"
                class="form-control form-control-sm"
                required
                :aria-invalid="Boolean(appNameError) && validationErrors.length > 0"
              />
            </div>
            <div class="col-md-6">
              <label for="app-tags" class="form-label small">Tags <span class="dc-optional-tag">(optional, comma-separated)</span></label>
              <input id="app-tags" v-model="tagsText" type="text" class="form-control form-control-sm" placeholder="web, internal, dotnet" />
            </div>
            <div class="col-12">
              <label for="app-root-path" class="form-label small fw-semibold">
                Project Root Folder
                <span v-if="rootPathRequired" class="text-danger" aria-hidden="true">*</span>
                <span v-else class="dc-optional-tag">(optional)</span>
              </label>
              <div class="input-group input-group-sm">
                <input
                  id="app-root-path"
                  v-model="draft.rootPath"
                  type="text"
                  class="form-control"
                  :required="rootPathRequired"
                  :aria-invalid="rootPathRequired && !draft.rootPath.trim() && validationErrors.length > 0"
                  placeholder="e.g. D:\Code\CompanyProject"
                />
                <button type="button" class="btn btn-outline-secondary d-inline-flex align-items-center gap-1" @click="browseProjectRoot()">
                  <FolderOpen :size="14" aria-hidden="true" />
                  <span>Browse</span>
                </button>
                <button
                  type="button"
                  class="btn btn-outline-primary d-inline-flex align-items-center gap-1"
                  :disabled="discovering || !draft.rootPath.trim()"
                  @click="discoverFromRoot()"
                >
                  <FolderSearch :size="14" aria-hidden="true" />
                  <span>{{ discovering ? 'Discovering...' : isNewMode ? 'Discover Repositories' : 'Rediscover Repositories' }}</span>
                </button>
              </div>
              <div class="form-text">
                All repositories and project folders under this project are restricted to this root folder.
              </div>
            </div>
            <div class="col-12">
              <label for="app-desc" class="form-label small">Description <span class="dc-optional-tag">(optional)</span></label>
              <input id="app-desc" v-model="draft.description" type="text" class="form-control form-control-sm" />
            </div>
            <div class="col-12">
              <label for="app-notes" class="form-label small">Notes <span class="dc-optional-tag">(optional)</span></label>
              <textarea id="app-notes" v-model="draft.notes" rows="2" class="form-control form-control-sm" />
            </div>
          </div>
        </div>
      </div>

      <div v-show="activeSection === 'repositories'" class="card">
        <div class="card-body">
          <div class="d-flex flex-wrap justify-content-between align-items-center gap-2 mb-3">
            <div>
              <h2 class="dc-section-heading">Repositories</h2>
              <p class="small text-body-secondary mb-0">
                Add one or many repositories under this project. Only Name and Local Folder Path are required.
              </p>
            </div>
            <button type="button" class="btn btn-outline-primary btn-sm d-inline-flex align-items-center gap-1" @click="addRepository()">
              <Plus :size="15" aria-hidden="true" />
              <span>Add Repository</span>
            </button>
          </div>

          <p v-if="draft.repositories.length === 0" class="text-body-secondary small mb-0">
            No repositories added yet. Select a Project Root Folder in Project Details and click <strong>Discover Repositories</strong>, or click <strong>Add Repository</strong>.
          </p>

          <div v-else class="d-flex flex-column gap-2">
            <div v-for="(repo, rIdx) in draft.repositories" :key="repo.id" class="dc-subcard">
              <div class="d-flex justify-content-between align-items-center gap-2">
                <button
                  type="button"
                  class="dc-subcard-toggle"
                  :aria-expanded="!collapsedRepoIds[repo.id]"
                  @click="toggleRepoCollapsed(repo.id)"
                >
                  <span class="d-flex align-items-center gap-2 min-w-0">
                    <ChevronRight v-if="collapsedRepoIds[repo.id]" :size="15" aria-hidden="true" class="flex-shrink-0" />
                    <ChevronDown v-else :size="15" aria-hidden="true" class="flex-shrink-0" />
                    <strong class="text-truncate">{{ repo.name.trim() || `Repository #${rIdx + 1}` }}</strong>
                    <span v-if="repo.type" class="badge text-bg-light border">{{ repo.type }}</span>
                    <span v-if="repo.ide" class="small text-body-secondary">{{ repo.ide }}</span>
                  </span>
                </button>
                <button type="button" class="btn btn-outline-danger btn-sm py-0 px-2 flex-shrink-0" @click="removeRepository(rIdx)">
                  Remove
                </button>
              </div>

              <div v-show="!collapsedRepoIds[repo.id]" class="mt-3 pt-2 border-top">
                <div class="row g-2">
                  <div class="col-md-4">
                    <label :for="`repo-name-${repo.id}`" class="form-label small">Repository Name <span class="text-danger" aria-hidden="true">*</span></label>
                    <input :id="`repo-name-${repo.id}`" v-model="repo.name" type="text" class="form-control form-control-sm" required placeholder="e.g. UI, API, MainRepo" />
                  </div>
                  <div class="col-md-3">
                    <label :for="`repo-type-${repo.id}`" class="form-label small">Type / Role <span class="dc-optional-tag">(optional)</span></label>
                    <select :id="`repo-type-${repo.id}`" v-model="repo.type" class="form-select form-select-sm">
                      <option value="">Unspecified</option>
                      <option value="ui">UI</option>
                      <option value="api">API</option>
                      <option value="database">Database</option>
                      <option value="worker">Worker</option>
                      <option value="shared-library">Shared Library</option>
                      <option value="other">Other</option>
                      <option v-if="repo.type === 'backend'" value="backend">Backend (legacy)</option>
                      <option v-if="repo.type === 'frontend'" value="frontend">Frontend (legacy)</option>
                      <option v-if="repo.type === 'sql'" value="sql">SQL (legacy)</option>
                      <option v-if="repo.type === 'shared'" value="shared">Shared (legacy)</option>
                    </select>
                  </div>
                  <div class="col-md-3">
                    <label :for="`repo-ide-${repo.id}`" class="form-label small">Preferred IDE <span class="dc-optional-tag">(optional)</span></label>
                    <select :id="`repo-ide-${repo.id}`" v-model="repo.ide" class="form-select form-select-sm">
                      <option value="">Not set</option>
                      <option value="visualStudio">Visual Studio{{ ideAvailabilitySuffix('visualStudio') }}</option>
                      <option value="vsCode">VS Code{{ ideAvailabilitySuffix('vsCode') }}</option>
                      <option value="ssms">SSMS{{ ideAvailabilitySuffix('ssms') }}</option>
                      <option value="none">None</option>
                      <option
                        v-if="repo.ide && repo.ide !== 'none' && !isSupportedIde(repo.ide)"
                        :value="repo.ide"
                      >
                        {{ repo.ide }} (custom)
                      </option>
                    </select>
                    <div v-if="isConfiguredIdeUnavailable(repo.ide)" class="text-warning-emphasis small mt-1">
                      {{ systemStore.getTool(repo.ide)?.note ?? 'Configured IDE is currently unavailable on this machine.' }}
                    </div>
                  </div>
                  <div class="col-md-2">
                    <label :for="`repo-branch-${repo.id}`" class="form-label small">Branch <span class="dc-optional-tag">(optional)</span></label>
                    <input :id="`repo-branch-${repo.id}`" v-model="repo.defaultBranch" type="text" class="form-control form-control-sm" placeholder="main" />
                  </div>
                  <div class="col-md-6">
                    <label :for="`repo-path-${repo.id}`" class="form-label small">Local Folder Path <span class="text-danger" aria-hidden="true">*</span></label>
                    <div class="input-group input-group-sm">
                      <input
                        :id="`repo-path-${repo.id}`"
                        v-model="repo.localPath"
                        type="text"
                        class="form-control"
                        required
                        :placeholder="draft.rootPath ? `${draft.rootPath}\\... or relative subfolder` : 'e.g. D:\\Code\\Project\\UI'"
                      />
                      <button type="button" class="btn btn-outline-secondary d-inline-flex align-items-center gap-1" @click="browseRepoFolder(repo)">
                        <FolderOpen :size="14" aria-hidden="true" />
                        <span>Browse</span>
                      </button>
                    </div>
                    <div
                      v-if="draft.rootPath.trim() && repo.localPath.trim() && !isCandidateInsideRoot(draft.rootPath, repo.localPath)"
                      class="text-danger small mt-1"
                    >
                      Path must stay inside the project root folder.
                    </div>
                  </div>
                  <div class="col-md-6">
                    <label :for="`repo-gh-${repo.id}`" class="form-label small">GitHub URL <span class="dc-optional-tag">(optional)</span></label>
                    <input :id="`repo-gh-${repo.id}`" v-model="repo.gitHubUrl" type="url" class="form-control form-control-sm" placeholder="https://github.com/org/repo" />
                  </div>
                </div>

                <div class="mt-3 pt-2 border-top">
                  <div class="d-flex justify-content-between align-items-center mb-1">
                    <span class="small fw-semibold">Run Commands <span class="dc-optional-tag">(optional)</span></span>
                    <button type="button" class="btn btn-outline-secondary btn-sm py-0" @click="addCommand(repo)">+ Command</button>
                  </div>
                  <div v-for="(cmd, cIdx) in repo.commands" :key="cmd.id" class="row g-2 align-items-end mb-2">
                    <div class="col-md-2">
                      <label :for="`cmd-lbl-${cmd.id}`" class="form-label small mb-0">Label</label>
                      <input :id="`cmd-lbl-${cmd.id}`" v-model="cmd.label" type="text" class="form-control form-control-sm" />
                    </div>
                    <div class="col-md-2">
                      <label :for="`cmd-exe-${cmd.id}`" class="form-label small mb-0">Executable</label>
                      <input :id="`cmd-exe-${cmd.id}`" v-model="cmd.executable" type="text" class="form-control form-control-sm" />
                    </div>
                    <div class="col-md-4">
                      <label :for="`cmd-args-${cmd.id}`" class="form-label small mb-0">Arguments (space-separated)</label>
                      <input
                        :id="`cmd-args-${cmd.id}`"
                        type="text"
                        class="form-control form-control-sm"
                        :value="cmd.arguments.join(' ')"
                        @input="(e) => { cmd.arguments = (e.target as HTMLInputElement).value.trim().split(/\s+/).filter(Boolean); }"
                      />
                    </div>
                    <div class="col-md-3">
                      <label :for="`cmd-wd-${cmd.id}`" class="form-label small mb-0">Working Dir <span class="dc-optional-tag">(optional)</span></label>
                      <input
                        :id="`cmd-wd-${cmd.id}`"
                        v-model="cmd.workingDirectory"
                        type="text"
                        class="form-control form-control-sm"
                        placeholder="Relative to repo root"
                      />
                      <div
                        v-if="cmd.workingDirectory.trim() && (draft.rootPath.trim() || repo.localPath.trim()) && !isCandidateInsideRoot(draft.rootPath.trim() && repo.localPath.trim() ? resolvePathUnderRoot(draft.rootPath, repo.localPath) : repo.localPath.trim() || draft.rootPath.trim(), cmd.workingDirectory)"
                        class="text-danger small mt-1"
                      >
                        Working directory must stay inside repository folder.
                      </div>
                    </div>
                    <div class="col-md-1">
                      <button type="button" class="btn btn-outline-danger btn-sm w-100" aria-label="Remove command" @click="repo.commands.splice(cIdx, 1)">
                        ×
                      </button>
                    </div>
                  </div>
                </div>
              </div>
            </div>
          </div>
        </div>
      </div>

      <div v-show="activeSection === 'folders'" class="card">
        <div class="card-body">
          <div class="d-flex flex-wrap justify-content-between align-items-center gap-2 mb-3">
            <div>
              <h2 class="dc-section-heading">Project Folders &amp; Resources <span class="dc-optional-tag">(optional)</span></h2>
              <p class="small text-body-secondary mb-0">
                Non-repository folders under the project root (such as Documentation, Scripts, or Config).
              </p>
            </div>
            <button type="button" class="btn btn-outline-primary btn-sm d-inline-flex align-items-center gap-1" @click="addProjectFolder()">
              <Plus :size="15" aria-hidden="true" />
              <span>Add Folder</span>
            </button>
          </div>

          <p v-if="draft.folders.length === 0" class="text-body-secondary small mb-0">
            No extra project folders configured.
          </p>

          <div v-for="(folder, fIdx) in draft.folders" :key="folder.id" class="dc-subcard mb-2">
            <div class="row g-2 align-items-end">
              <div class="col-md-3">
                <label :for="`pf-name-${folder.id}`" class="form-label small mb-0">Name <span class="text-danger" aria-hidden="true">*</span></label>
                <input :id="`pf-name-${folder.id}`" v-model="folder.name" type="text" class="form-control form-control-sm" placeholder="e.g. Documentation" />
              </div>
              <div class="col-md-2">
                <label :for="`pf-kind-${folder.id}`" class="form-label small mb-0">Kind</label>
                <select :id="`pf-kind-${folder.id}`" v-model="folder.kind" class="form-select form-select-sm">
                  <option value="folder">Folder</option>
                  <option value="docs">Docs</option>
                  <option value="scripts">Scripts</option>
                  <option value="config">Config</option>
                  <option value="other">Other</option>
                </select>
              </div>
              <div class="col-md-4">
                <label :for="`pf-path-${folder.id}`" class="form-label small mb-0">Local Folder Path <span class="text-danger" aria-hidden="true">*</span></label>
                <div class="input-group input-group-sm">
                  <input :id="`pf-path-${folder.id}`" v-model="folder.localPath" type="text" class="form-control" />
                  <button type="button" class="btn btn-outline-secondary" aria-label="Browse folder" @click="browseProjectFolder(folder)">
                    <FolderOpen :size="14" aria-hidden="true" />
                  </button>
                </div>
                <div
                  v-if="draft.rootPath.trim() && folder.localPath.trim() && !isCandidateInsideRoot(draft.rootPath, folder.localPath)"
                  class="text-danger small mt-1"
                >
                  Path must stay inside the project root folder.
                </div>
              </div>
              <div class="col-md-2">
                <label :for="`pf-notes-${folder.id}`" class="form-label small mb-0">Notes <span class="dc-optional-tag">(optional)</span></label>
                <input :id="`pf-notes-${folder.id}`" v-model="folder.notes" type="text" class="form-control form-control-sm" />
              </div>
              <div class="col-md-1 text-end">
                <button type="button" class="btn btn-outline-danger btn-sm w-100" aria-label="Remove project folder" @click="removeProjectFolder(fIdx)">
                  ×
                </button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <div v-show="activeSection === 'environments'" class="card">
        <div class="card-body">
          <div class="d-flex flex-wrap justify-content-between align-items-center gap-2 mb-3">
            <h2 class="dc-section-heading">Environments &amp; Resources</h2>
            <button type="button" class="btn btn-outline-primary btn-sm d-inline-flex align-items-center gap-1" @click="addEnvironment()">
              <Plus :size="15" aria-hidden="true" />
              <span>Add Environment</span>
            </button>
          </div>

          <p v-if="draft.environments.length === 0" class="small text-body-secondary mb-0">
            No environments configured. Click <strong>Add Environment</strong> to add DEV, QA, PROD, or custom environments.
          </p>

          <template v-else>
            <div role="tablist" aria-label="Edit environments" class="dc-env-tablist mb-3">
              <button
                v-for="env in draft.environments"
                :key="env.id"
                type="button"
                role="tab"
                class="dc-env-pill"
                :class="{ 'is-selected': activeEnvId === env.id, 'is-prod': env.isProduction }"
                :aria-selected="activeEnvId === env.id"
                @click="activeEnvId = env.id"
              >
                <span class="dc-env-dot" :class="env.isProduction ? 'is-prod' : 'is-nonprod'" aria-hidden="true" />
                <span>{{ env.name.trim() || 'Unnamed' }}</span>
                <span class="badge dc-count-badge">{{ env.resources.length }}</span>
              </button>
            </div>

            <div
              v-for="(env, eIdx) in draft.environments"
              v-show="activeEnvId === env.id"
              :key="env.id"
              class="dc-subcard"
            >
              <div class="row g-2 align-items-end mb-3">
                <div class="col-md-4">
                  <label :for="`env-name-${env.id}`" class="form-label small">Environment Name <span class="text-danger" aria-hidden="true">*</span></label>
                  <input :id="`env-name-${env.id}`" v-model="env.name" type="text" class="form-control form-control-sm" />
                </div>
                <div class="col-md-2">
                  <label :for="`env-order-${env.id}`" class="form-label small">Order</label>
                  <input :id="`env-order-${env.id}`" v-model.number="env.order" type="number" class="form-control form-control-sm" />
                </div>
                <div class="col-md-4">
                  <div class="form-check">
                    <input :id="`env-prod-${env.id}`" v-model="env.isProduction" type="checkbox" class="form-check-input" />
                    <label :for="`env-prod-${env.id}`" class="form-check-label small text-danger fw-semibold">
                      Production environment
                    </label>
                  </div>
                </div>
                <div class="col-md-2 text-end">
                  <button type="button" class="btn btn-outline-danger btn-sm" @click="removeEnvironment(eIdx)">Remove Env</button>
                </div>
              </div>

              <div class="d-flex flex-wrap gap-1 mb-3">
                <button type="button" class="btn btn-outline-secondary btn-sm py-0" @click="addResource(env, 'url')">+ URL</button>
                <button type="button" class="btn btn-outline-secondary btn-sm py-0" @click="addResource(env, 'sql')">+ SQL</button>
                <button type="button" class="btn btn-outline-secondary btn-sm py-0" @click="addResource(env, 'server')">+ Server</button>
                <button type="button" class="btn btn-outline-secondary btn-sm py-0" @click="addResource(env, 'folder')">+ Folder</button>
                <button type="button" class="btn btn-outline-secondary btn-sm py-0" @click="addResource(env, 'cloud')">+ Cloud</button>
                <button type="button" class="btn btn-outline-secondary btn-sm py-0" @click="addResource(env, 'other')">+ Other</button>
              </div>

              <p v-if="env.resources.length === 0" class="small text-body-secondary mb-0">
                No resources in this environment yet. Use the buttons above to add URLs, SQL servers, hosts, or folders.
              </p>

              <div v-for="(res, resIdx) in env.resources" :key="res.id" class="border rounded p-3 mb-2 bg-body">
                <div class="row g-2 align-items-end mb-2">
                  <div class="col-md-3">
                    <label :for="`res-kind-${res.id}`" class="form-label small mb-0">Kind</label>
                    <select
                      :id="`res-kind-${res.id}`"
                      class="form-select form-select-sm"
                      :value="res.kind"
                      @change="(e) => changeResourceKind(res, (e.target as HTMLSelectElement).value as ResourceKind)"
                    >
                      <option value="url">url</option>
                      <option value="sql">sql</option>
                      <option value="server">server</option>
                      <option value="folder">folder</option>
                      <option value="cloud">cloud</option>
                      <option value="other">other</option>
                    </select>
                  </div>
                  <div class="col-md-7">
                    <label :for="`res-label-${res.id}`" class="form-label small mb-0">Label <span class="text-danger" aria-hidden="true">*</span></label>
                    <input :id="`res-label-${res.id}`" v-model="res.label" type="text" class="form-control form-control-sm" />
                  </div>
                  <div class="col-md-2 text-end">
                    <button type="button" class="btn btn-outline-danger btn-sm" @click="removeResource(env, resIdx)">Remove</button>
                  </div>
                </div>

                <div class="row g-2">
                  <div v-for="(_, fKey) in res.fields" :key="fKey" class="col-md-6">
                    <div class="d-flex justify-content-between align-items-center">
                      <label :for="`res-f-${res.id}-${fKey}`" class="form-label small mb-0">{{ fKey }}</label>
                      <button
                        type="button"
                        class="btn btn-link btn-sm text-danger p-0 text-decoration-none"
                        @click="removeField(res, String(fKey))"
                      >
                        remove
                      </button>
                    </div>
                    <input
                      :id="`res-f-${res.id}-${fKey}`"
                      v-model="res.fields[fKey]"
                      type="text"
                      class="form-control form-control-sm"
                    />
                  </div>
                </div>

                <div class="row g-2 align-items-end mt-2 pt-2 border-top">
                  <div class="col-md-4">
                    <label :for="`cf-k-${res.id}`" class="form-label small mb-0">Custom Field Key</label>
                    <input :id="`cf-k-${res.id}`" v-model="customFieldKey[res.id]" type="text" class="form-control form-control-sm" placeholder="e.g. teamChannel" />
                  </div>
                  <div class="col-md-6">
                    <label :for="`cf-v-${res.id}`" class="form-label small mb-0">Value</label>
                    <input :id="`cf-v-${res.id}`" v-model="customFieldVal[res.id]" type="text" class="form-control form-control-sm" />
                  </div>
                  <div class="col-md-2">
                    <button type="button" class="btn btn-outline-secondary btn-sm w-100" @click="addCustomField(res)">Add Field</button>
                  </div>
                </div>
              </div>
            </div>
          </template>
        </div>
      </div>

      <div class="dc-compact-card d-flex flex-wrap justify-content-between align-items-center gap-2">
        <button
          v-if="!isNewMode"
          type="button"
          class="btn btn-outline-danger btn-sm d-inline-flex align-items-center gap-1"
          :disabled="store.saving"
          @click="deleteDialogOpen = true"
        >
          <Trash2 :size="15" aria-hidden="true" />
          <span>Delete Project</span>
        </button>
        <span v-else />

        <div class="d-flex gap-2">
          <button type="button" class="btn btn-outline-secondary btn-sm" @click="router.push('/')">Cancel</button>
          <button type="submit" class="btn btn-primary btn-sm d-inline-flex align-items-center gap-1" :disabled="store.saving">
            <Save :size="15" aria-hidden="true" />
            <span>{{ store.saving ? 'Saving...' : 'Save Project' }}</span>
          </button>
        </div>
      </div>
    </form>

    <ConfirmDialog
      :open="deleteDialogOpen"
      title="Delete Project"
      :message="`Delete '${draft.name}' from DevCompass? A backup of config.json will be created before saving.`"
      confirm-label="Delete"
      :danger="true"
      @confirm="confirmDelete()"
      @cancel="deleteDialogOpen = false"
    />
  </section>
</template>
