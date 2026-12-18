import { defineStore } from 'pinia';
import { computed, ref } from 'vue';
import { ApiError } from '../api/client';
import * as configApi from '../api/configApi';
import {
  createGuid,
  resolvePathUnderRoot,
  type AppConfig,
  type ApplicationRecord,
  type BackupEntry,
  type EnvironmentRecord,
  type RepoIde,
  type RepositoryRecord,
  type UserState
} from '../types/config';

function defaultUserState(): UserState {
  return {
    favourites: [],
    recentApplicationIds: [],
    lastSelectedApplicationId: null,
    lastSelectedEnvironmentByApp: {},
    theme: 'light',
    toolPaths: {},
    localRepositoryPathOverrides: {},
    commandApprovals: {}
  };
}

export const useCompassStore = defineStore('compass', () => {
  const config = ref<AppConfig>({ schemaVersion: 1, revision: 1, applications: [] });
  const isCorrupt = ref(false);
  const corruptError = ref<string | null>(null);
  const backups = ref<BackupEntry[]>([]);
  const state = ref<UserState>(defaultUserState());
  const loading = ref(false);
  const saving = ref(false);
  const error = ref<string | null>(null);
  const statusAnnouncement = ref<string | null>(null);
  const searchOpen = ref(false);

  const applications = computed(() => config.value.applications);

  const selectedAppId = computed(() => {
    const id = state.value.lastSelectedApplicationId;
    if (id && applications.value.some((a) => a.id === id)) {
      return id;
    }
    return applications.value[0]?.id ?? null;
  });

  const selectedApp = computed<ApplicationRecord | null>(() => {
    if (!selectedAppId.value) return null;
    return applications.value.find((a) => a.id === selectedAppId.value) ?? null;
  });

  const sortedEnvironments = computed<EnvironmentRecord[]>(() => {
    if (!selectedApp.value) return [];
    return [...selectedApp.value.environments].sort((a, b) => a.order - b.order);
  });

  const selectedEnvironment = computed<EnvironmentRecord | null>(() => {
    const app = selectedApp.value;
    if (!app || sortedEnvironments.value.length === 0) return null;
    const savedEnvId = state.value.lastSelectedEnvironmentByApp[app.id];
    return sortedEnvironments.value.find((e) => e.id === savedEnvId) ?? sortedEnvironments.value[0];
  });

  const favouriteApps = computed(() => {
    const favSet = new Set(state.value.favourites);
    return applications.value.filter((a) => favSet.has(a.id));
  });

  const recentApps = computed(() => {
    const byId = new Map(applications.value.map((a) => [a.id, a]));
    return state.value.recentApplicationIds
      .map((id) => byId.get(id))
      .filter((a): a is ApplicationRecord => Boolean(a));
  });

  function applyTheme(theme: 'light' | 'dark'): void {
    document.documentElement.setAttribute('data-bs-theme', theme);
    document.documentElement.style.colorScheme = theme;
  }

  function announce(message: string): void {
    statusAnnouncement.value = message;
  }

  function isFavourite(appId: string): boolean {
    return state.value.favourites.includes(appId);
  }

  function effectiveRepoPath(repo: RepositoryRecord, rootPath?: string): { path: string; isOverride: boolean } {
    const override = state.value.localRepositoryPathOverrides[repo.id];
    const base = override && override.trim().length > 0 ? override.trim() : repo.localPath;
    const isOverride = Boolean(override && override.trim().length > 0);
    const resolved = rootPath && base ? resolvePathUnderRoot(rootPath, base) : base;
    return { path: resolved, isOverride };
  }

  async function loadAll(): Promise<void> {
    loading.value = true;
    error.value = null;

    try {
      const [configResult, userState] = await Promise.all([configApi.getConfig(), configApi.getState()]);
      isCorrupt.value = configResult.isCorrupt;
      corruptError.value = configResult.corruptError;
      backups.value = configResult.backups;
      if (configResult.config) {
        config.value = configResult.config;
      }
      state.value = userState;
      applyTheme(userState.theme);
    } catch (err) {
      error.value = formatError(err, 'Failed to load DevCompass configuration.');
    } finally {
      loading.value = false;
    }
  }

  async function persistState(nextState: UserState): Promise<boolean> {
    const previous = state.value;
    state.value = nextState;
    applyTheme(nextState.theme);
    try {
      state.value = await configApi.saveState(nextState);
      return true;
    } catch (err) {
      state.value = previous;
      applyTheme(previous.theme);
      error.value = formatError(err, 'Failed to save personal settings.');
      return false;
    }
  }

  async function selectApplication(appId: string, envId?: string): Promise<void> {
    const recent = [appId, ...state.value.recentApplicationIds.filter((id) => id !== appId)].slice(0, 10);
    const nextEnvMap = { ...state.value.lastSelectedEnvironmentByApp };
    if (envId) {
      nextEnvMap[appId] = envId;
    }
    await persistState({
      ...state.value,
      lastSelectedApplicationId: appId,
      recentApplicationIds: recent,
      lastSelectedEnvironmentByApp: nextEnvMap
    });
  }

  async function selectEnvironment(appId: string, envId: string): Promise<void> {
    await persistState({
      ...state.value,
      lastSelectedEnvironmentByApp: {
        ...state.value.lastSelectedEnvironmentByApp,
        [appId]: envId
      }
    });
  }

  async function toggleFavourite(appId: string): Promise<void> {
    const exists = state.value.favourites.includes(appId);
    const favourites = exists
      ? state.value.favourites.filter((id) => id !== appId)
      : [...state.value.favourites, appId];

    await persistState({
      ...state.value,
      favourites
    });
    announce(exists ? 'Removed from favourites.' : 'Added to favourites.');
  }

  async function toggleTheme(): Promise<void> {
    const nextTheme = state.value.theme === 'dark' ? 'light' : 'dark';
    await persistState({
      ...state.value,
      theme: nextTheme
    });
  }

  async function setRepoPathOverride(repoId: string, localPath: string): Promise<boolean> {
    const nextOverrides = { ...state.value.localRepositoryPathOverrides };
    const trimmed = localPath.trim();
    if (trimmed) {
      nextOverrides[repoId] = trimmed;
    } else {
      delete nextOverrides[repoId];
    }

    return await persistState({
      ...state.value,
      localRepositoryPathOverrides: nextOverrides
    });
  }

  async function saveApplication(app: ApplicationRecord, isNew: boolean): Promise<ApplicationRecord> {
    saving.value = true;
    error.value = null;

    try {
      const updatedConfig = isNew
        ? await configApi.createApplication(config.value.revision, app)
        : await configApi.updateApplication(app.id, config.value.revision, app);

      config.value = updatedConfig;
      backups.value = await configApi.getBackups();

      const savedApp = updatedConfig.applications.find(
        (a) => a.id === app.id || a.name.toLowerCase() === app.name.trim().toLowerCase()
      );
      if (savedApp) {
        await selectApplication(savedApp.id);
      }
      announce(`Saved ${app.name}.`);
      return savedApp ?? app;
    } finally {
      saving.value = false;
    }
  }

  async function setRepositoryIde(
    appId: string,
    repoId: string,
    ide: RepoIde | string
  ): Promise<ApplicationRecord | null> {
    const app = applications.value.find((a) => a.id === appId);
    if (!app) return null;

    const updatedApp = JSON.parse(JSON.stringify(app)) as ApplicationRecord;
    const repo = updatedApp.repositories.find((r) => r.id === repoId);
    if (!repo) return null;

    repo.ide = ide;
    return await saveApplication(updatedApp, false);
  }

  async function removeApplication(appId: string): Promise<void> {
    saving.value = true;
    error.value = null;
    try {
      config.value = await configApi.deleteApplication(appId, config.value.revision);
      backups.value = await configApi.getBackups();
      state.value = await configApi.getState();
      announce('Application deleted.');
    } finally {
      saving.value = false;
    }
  }

  async function loadSampleApplication(): Promise<void> {
    const backendRepoId = createGuid();
    const frontendRepoId = createGuid();
    const sqlRepoId = createGuid();

    const sample: ApplicationRecord = {
      id: createGuid(),
      name: 'Sample Project',
      description: 'Sample multi-repository project showing UI, API, Database repositories and a project folder.',
      tags: ['sample', 'web'],
      notes: 'Synthetic sample configuration. Replace with your project details in the Editor.',
      rootPath: 'C:\\src\\sample-project',
      repositories: [
        {
          id: backendRepoId,
          name: 'Sample API',
          type: 'api',
          gitHubUrl: 'https://github.com/example-org/sample-api',
          defaultBranch: 'main',
          localPath: 'C:\\src\\sample-project\\api',
          ide: 'visualStudio',
          commands: [
            {
              id: createGuid(),
              label: 'Run API',
              executable: 'dotnet',
              arguments: ['run'],
              workingDirectory: ''
            }
          ]
        },
        {
          id: frontendRepoId,
          name: 'Sample UI',
          type: 'ui',
          gitHubUrl: 'https://github.com/example-org/sample-ui',
          defaultBranch: 'main',
          localPath: 'C:\\src\\sample-project\\ui',
          ide: 'vsCode',
          commands: [
            {
              id: createGuid(),
              label: 'Run UI',
              executable: 'npm',
              arguments: ['run', 'dev'],
              workingDirectory: ''
            }
          ]
        },
        {
          id: sqlRepoId,
          name: 'Sample DB',
          type: 'database',
          gitHubUrl: 'https://github.com/example-org/sample-db',
          defaultBranch: 'main',
          localPath: 'C:\\src\\sample-project\\db',
          ide: 'ssms',
          commands: []
        }
      ],
      folders: [
        {
          id: createGuid(),
          name: 'Documentation',
          localPath: 'C:\\src\\sample-project\\docs',
          kind: 'docs',
          notes: 'Architecture notes and runbooks'
        }
      ],
      environments: [
        {
          id: createGuid(),
          name: 'DEV',
          order: 1,
          isProduction: false,
          resources: [
            {
              id: createGuid(),
              kind: 'url',
              label: 'Web Portal',
              fields: { url: 'https://dev.example.com/sample', role: 'site' },
              notes: ''
            },
            {
              id: createGuid(),
              kind: 'url',
              label: 'Swagger API',
              fields: { url: 'https://dev-api.example.com/swagger', role: 'swagger' },
              notes: ''
            },
            {
              id: createGuid(),
              kind: 'sql',
              label: 'Main DB',
              fields: { server: 'DEVSQL01', instance: '', port: '1433', database: 'SampleDb', auth: 'windows' },
              notes: ''
            },
            {
              id: createGuid(),
              kind: 'server',
              label: 'IIS App Server',
              fields: { host: 'DEVWEB01', siteName: 'SampleWeb', appPool: 'SamplePool', physicalPath: 'D:\\Sites\\Sample' },
              notes: ''
            }
          ]
        },
        {
          id: createGuid(),
          name: 'QA',
          order: 2,
          isProduction: false,
          resources: [
            {
              id: createGuid(),
              kind: 'url',
              label: 'QA Portal',
              fields: { url: 'https://qa.example.com/sample', role: 'site' },
              notes: ''
            },
            {
              id: createGuid(),
              kind: 'sql',
              label: 'QA DB',
              fields: { server: 'QASQL01', instance: '', port: '1433', database: 'SampleDb', auth: 'windows' },
              notes: ''
            }
          ]
        },
        {
          id: createGuid(),
          name: 'PROD',
          order: 3,
          isProduction: true,
          resources: [
            {
              id: createGuid(),
              kind: 'url',
              label: 'Production Portal',
              fields: { url: 'https://prod.example.com/sample', role: 'site' },
              notes: 'Verify change ticket before making updates.'
            },
            {
              id: createGuid(),
              kind: 'sql',
              label: 'Production DB',
              fields: { server: 'PRODSQL01', instance: '', port: '1433', database: 'SampleDb', auth: 'windows' },
              notes: 'Read-only queries unless approved.'
            },
            {
              id: createGuid(),
              kind: 'other',
              label: 'Support Alias',
              fields: { teamChannel: '#sample-ops', tier: 'Tier-1' },
              notes: ''
            }
          ]
        }
      ]
    };

    await saveApplication(sample, true);
  }

  async function recoverLatestBackup(backupFileName?: string): Promise<void> {
    saving.value = true;
    error.value = null;
    try {
      config.value = await configApi.recoverBackup(backupFileName);
      isCorrupt.value = false;
      corruptError.value = null;
      backups.value = await configApi.getBackups();
      announce('Configuration restored from backup.');
    } catch (err) {
      error.value = formatError(err, 'Could not restore backup.');
    } finally {
      saving.value = false;
    }
  }

  async function refreshAfterImport(importedConfig: AppConfig): Promise<void> {
    config.value = importedConfig;
    isCorrupt.value = false;
    corruptError.value = null;
    backups.value = await configApi.getBackups();
    state.value = await configApi.getState();
    announce('Configuration imported and command approvals cleared.');
  }

  return {
    config,
    isCorrupt,
    corruptError,
    backups,
    state,
    loading,
    saving,
    error,
    statusAnnouncement,
    searchOpen,
    applications,
    selectedAppId,
    selectedApp,
    sortedEnvironments,
    selectedEnvironment,
    favouriteApps,
    recentApps,
    isFavourite,
    effectiveRepoPath,
    loadAll,
    selectApplication,
    selectEnvironment,
    toggleFavourite,
    toggleTheme,
    setRepoPathOverride,
    saveApplication,
    setRepositoryIde,
    removeApplication,
    loadSampleApplication,
    recoverLatestBackup,
    refreshAfterImport,
    announce
  };
});

export function formatError(err: unknown, fallback: string): string {
  if (err instanceof ApiError) {
    return `${err.title}: ${err.message}`;
  }
  if (err instanceof Error) {
    return err.message;
  }
  return fallback;
}
