import { defineStore } from 'pinia';
import { computed, ref } from 'vue';
import * as actionsApi from '../api/actionsApi';
import { ApiError, fetchSystemHealth, probeUnauthenticatedHealth } from '../api/client';
import { hasSessionToken } from '../api/sessionToken';
import type { ToolInfo } from '../types/actions';
import type { SystemHealth } from '../types/system';

export const SUPPORTED_IDE_IDS = ['visualStudio', 'vsCode', 'ssms'] as const;
export type SupportedIdeId = (typeof SUPPORTED_IDE_IDS)[number];

export const useSystemStore = defineStore('system', () => {
  const health = ref<SystemHealth | null>(null);
  const loading = ref(false);
  const error = ref<string | null>(null);
  const tokenPresent = ref(hasSessionToken());
  const unauthenticatedProbe = ref<{ status: number; detail: string } | null>(null);

  const tools = ref<ToolInfo[]>([]);
  const toolsLoading = ref(false);
  const toolsLoaded = ref(false);
  const toolsError = ref<string | null>(null);

  const ideTools = computed<ToolInfo[]>(() =>
    SUPPORTED_IDE_IDS.map((id) => {
      const found = tools.value.find((t) => t.id.toLowerCase() === id.toLowerCase());
      if (found) return found;
      return {
        id,
        displayName: id === 'visualStudio' ? 'Visual Studio' : id === 'vsCode' ? 'VS Code' : 'SSMS',
        available: false,
        resolvedPath: null,
        version: null,
        overridePath: null,
        note: 'Tool status not yet detected.'
      };
    })
  );

  function getTool(id: string): ToolInfo | undefined {
    return tools.value.find((t) => t.id.toLowerCase() === id.toLowerCase());
  }

  async function loadTools(force = false): Promise<ToolInfo[]> {
    if (toolsLoaded.value && !force) {
      return tools.value;
    }
    toolsLoading.value = true;
    toolsError.value = null;
    try {
      tools.value = await actionsApi.getTools();
      toolsLoaded.value = true;
    } catch (err) {
      if (err instanceof ApiError) {
        toolsError.value = `${err.title}: ${err.message}`;
      } else if (err instanceof Error) {
        toolsError.value = err.message;
      } else {
        toolsError.value = 'Could not detect local tools.';
      }
    } finally {
      toolsLoading.value = false;
    }
    return tools.value;
  }

  async function loadHealth(): Promise<void> {
    tokenPresent.value = hasSessionToken();
    loading.value = true;
    error.value = null;

    try {
      health.value = await fetchSystemHealth();
    } catch (err) {
      if (err instanceof ApiError) {
        error.value = `${err.title}: ${err.message}`;
      } else if (err instanceof Error) {
        error.value = err.message;
      } else {
        error.value = 'Could not reach the DevCompass local API.';
      }
    } finally {
      loading.value = false;
    }
  }

  async function testUnauthenticatedRejection(): Promise<void> {
    unauthenticatedProbe.value = await probeUnauthenticatedHealth();
  }

  return {
    health,
    loading,
    error,
    tokenPresent,
    unauthenticatedProbe,
    tools,
    toolsLoading,
    toolsLoaded,
    toolsError,
    ideTools,
    getTool,
    loadTools,
    loadHealth,
    testUnauthenticatedRejection
  };
});
