<script setup lang="ts">
import { computed } from 'vue';
import { RouterLink } from 'vue-router';
import {
  AlertTriangle,
  Check,
  Copy,
  Database,
  ExternalLink,
  Folder,
  FolderOpen,
  Globe,
  HardDrive,
  Layers,
  Monitor,
  Server
} from '@lucide/vue';
import type { LaunchActionRequest } from '../types/actions';
import { isSafeHttpUrl, type ApplicationRecord, type EnvironmentRecord, type ResourceRecord } from '../types/config';

const props = defineProps<{
  application: ApplicationRecord;
  environments: EnvironmentRecord[];
  selectedEnvironment: EnvironmentRecord | null;
  copiedKey: string | null;
}>();

const emit = defineEmits<{
  selectEnvironment: [envId: string];
  copyValue: [key: string, value: string];
  runAction: [action: string, payload: LaunchActionRequest];
}>();

interface ResourceGroup {
  key: string;
  title: string;
  resources: ResourceRecord[];
}

const groupedResources = computed<ResourceGroup[]>(() => {
  const env = props.selectedEnvironment;
  if (!env) return [];

  const buckets: Record<string, ResourceRecord[]> = {
    url: [],
    sql: [],
    server: [],
    folder: [],
    cloud: [],
    other: []
  };

  for (const res of env.resources) {
    const kind = res.kind.toLowerCase();
    if (kind in buckets) {
      buckets[kind].push(res);
    } else {
      buckets.other.push(res);
    }
  }

  const orderedMeta: Array<{ key: string; title: string }> = [
    { key: 'url', title: 'Web & URLs' },
    { key: 'sql', title: 'SQL Databases' },
    { key: 'server', title: 'Servers & IIS' },
    { key: 'folder', title: 'Folders' },
    { key: 'cloud', title: 'Cloud' },
    { key: 'other', title: 'Others' }
  ];

  return orderedMeta
    .map((m) => ({ key: m.key, title: m.title, resources: buckets[m.key] }))
    .filter((g) => g.resources.length > 0);
});

function nonEmptyFields(res: ResourceRecord): Array<[string, string]> {
  return Object.entries(res.fields).filter(([, val]) => Boolean(val && val.trim().length > 0));
}
</script>

<template>
  <section class="dc-pane d-flex flex-column" aria-labelledby="env-panel-heading">
    <div class="dc-pane-header">
      <div class="d-flex align-items-center justify-content-between gap-2">
        <h2 id="env-panel-heading" class="h6 mb-0 d-flex align-items-center gap-2">
          <Layers :size="16" aria-hidden="true" class="dc-pane-icon" />
          <span>Environments</span>
          <span class="badge dc-count-badge">{{ environments.length }}</span>
        </h2>
        <span
          v-if="selectedEnvironment"
          class="small fw-semibold"
          :class="selectedEnvironment.isProduction ? 'text-danger' : 'text-body-secondary'"
        >
          {{ selectedEnvironment.name }}
        </span>
      </div>

      <div
        v-if="environments.length > 0"
        role="tablist"
        aria-label="Environments"
        class="dc-env-tablist mt-2"
      >
        <button
          v-for="env in environments"
          :key="env.id"
          type="button"
          role="tab"
          class="dc-env-pill"
          :class="{
            'is-selected': selectedEnvironment?.id === env.id,
            'is-prod': env.isProduction
          }"
          :aria-selected="selectedEnvironment?.id === env.id"
          @click="emit('selectEnvironment', env.id)"
        >
          <span
            class="dc-env-dot"
            :class="env.isProduction ? 'is-prod' : 'is-nonprod'"
            aria-hidden="true"
          />
          <span>{{ env.name }}</span>
          <span v-if="env.isProduction" class="badge text-bg-danger ms-1">PROD</span>
        </button>
      </div>
    </div>

    <div class="dc-pane-body">
      <div v-if="environments.length === 0" class="dc-empty-state">
        <Layers :size="24" aria-hidden="true" class="mb-2 opacity-75" />
        <p class="fw-semibold mb-1">No environments configured</p>
        <p class="small text-body-secondary mb-2">
          Configure DEV, QA, PROD, or custom environments for this project.
        </p>
        <RouterLink
          :to="`/editor?appId=${encodeURIComponent(application.id)}`"
          class="btn btn-outline-primary btn-sm"
        >
          Add in Editor
        </RouterLink>
      </div>

      <template v-else-if="selectedEnvironment">
        <div
          v-if="selectedEnvironment.isProduction"
          class="production-banner mb-3 d-flex align-items-center gap-2 small"
          role="status"
        >
          <AlertTriangle :size="17" aria-hidden="true" class="flex-shrink-0" />
          <span>PRODUCTION ENVIRONMENT — Verify before opening tools or making changes.</span>
        </div>

        <div v-if="groupedResources.length === 0" class="dc-empty-state">
          <HardDrive :size="22" aria-hidden="true" class="mb-2 opacity-75" />
          <p class="fw-semibold mb-1">No resources in {{ selectedEnvironment.name }}</p>
          <p class="small text-body-secondary mb-2">
            Add URLs, databases, servers, or folders for this environment in the Editor.
          </p>
          <RouterLink
            :to="`/editor?appId=${encodeURIComponent(application.id)}`"
            class="btn btn-outline-secondary btn-sm"
          >
            Edit Resources
          </RouterLink>
        </div>

        <div v-else class="d-flex flex-column gap-3">
          <div v-for="group in groupedResources" :key="group.key">
            <h3 class="dc-resource-group-title">
              <Globe v-if="group.key === 'url'" :size="14" aria-hidden="true" />
              <Database v-else-if="group.key === 'sql'" :size="14" aria-hidden="true" />
              <Server v-else-if="group.key === 'server' || group.key === 'cloud'" :size="14" aria-hidden="true" />
              <Folder v-else-if="group.key === 'folder'" :size="14" aria-hidden="true" />
              <HardDrive v-else :size="14" aria-hidden="true" />
              <span>{{ group.title }}</span>
            </h3>

            <div class="d-flex flex-column gap-2">
              <article v-for="res in group.resources" :key="res.id" class="dc-resource-card">
                <div class="d-flex justify-content-between align-items-start gap-2 mb-2">
                  <h4 class="h6 mb-0 text-break">{{ res.label }}</h4>
                  <span class="badge text-bg-light border text-uppercase flex-shrink-0">{{ res.kind }}</span>
                </div>

                <dl v-if="nonEmptyFields(res).length > 0" class="dc-resource-dl mb-2">
                  <template v-for="[fieldKey, val] in nonEmptyFields(res)" :key="fieldKey">
                    <dt class="text-body-secondary">{{ fieldKey }}</dt>
                    <dd class="d-flex align-items-center justify-content-between gap-2 text-break">
                      <a
                        v-if="(fieldKey === 'url' || fieldKey === 'portalUrl') && isSafeHttpUrl(val)"
                        :href="val"
                        target="_blank"
                        rel="noopener noreferrer"
                        class="d-inline-flex align-items-center gap-1 text-break"
                      >
                        <span>{{ val }}</span>
                        <ExternalLink :size="12" aria-hidden="true" class="flex-shrink-0" />
                      </a>
                      <span v-else>{{ val }}</span>

                      <button
                        type="button"
                        class="btn btn-outline-secondary btn-sm py-0 px-1 flex-shrink-0"
                        :aria-label="`Copy ${fieldKey} for ${res.label}`"
                        :title="`Copy ${fieldKey}`"
                        @click="emit('copyValue', `${res.id}:${fieldKey}`, val)"
                      >
                        <Check v-if="copiedKey === `${res.id}:${fieldKey}`" :size="12" aria-hidden="true" />
                        <Copy v-else :size="12" aria-hidden="true" />
                      </button>
                    </dd>
                  </template>
                </dl>

                <p v-if="res.notes" class="small text-body-secondary mb-2 pt-2 border-top">
                  {{ res.notes }}
                </p>

                <div class="d-flex flex-wrap gap-1 pt-2 border-top">
                  <button
                    v-if="res.kind === 'url' || (res.kind === 'cloud' && res.fields.portalUrl)"
                    type="button"
                    class="btn btn-outline-primary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                    @click="emit('runAction', 'url', { applicationId: application.id, environmentId: selectedEnvironment.id, resourceId: res.id })"
                  >
                    <ExternalLink :size="12" aria-hidden="true" />
                    <span>{{ res.kind === 'cloud' ? 'Open Portal' : 'Open URL' }}</span>
                  </button>

                  <button
                    v-if="res.kind === 'sql'"
                    type="button"
                    class="btn btn-outline-primary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                    @click="emit('runAction', 'ssms', { applicationId: application.id, environmentId: selectedEnvironment.id, resourceId: res.id })"
                  >
                    <Database :size="12" aria-hidden="true" />
                    <span>Open SSMS</span>
                  </button>

                  <template v-if="res.kind === 'server'">
                    <button
                      type="button"
                      class="btn btn-outline-primary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                      @click="emit('runAction', 'rdp', { applicationId: application.id, environmentId: selectedEnvironment.id, resourceId: res.id })"
                    >
                      <Monitor :size="12" aria-hidden="true" />
                      <span>Remote Desktop</span>
                    </button>
                    <button
                      type="button"
                      class="btn btn-outline-secondary btn-sm py-0 px-2"
                      @click="emit('runAction', 'iis', { applicationId: application.id, environmentId: selectedEnvironment.id, resourceId: res.id })"
                    >
                      IIS Manager
                    </button>
                    <button
                      v-if="res.fields.physicalPath"
                      type="button"
                      class="btn btn-outline-secondary btn-sm py-0 px-2"
                      @click="emit('runAction', 'folder', { applicationId: application.id, environmentId: selectedEnvironment.id, resourceId: res.id })"
                    >
                      Open Path
                    </button>
                  </template>

                  <button
                    v-if="res.kind === 'folder'"
                    type="button"
                    class="btn btn-outline-primary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                    @click="emit('runAction', 'folder', { applicationId: application.id, environmentId: selectedEnvironment.id, resourceId: res.id })"
                  >
                    <FolderOpen :size="12" aria-hidden="true" />
                    <span>Open Folder</span>
                  </button>
                </div>
              </article>
            </div>
          </div>
        </div>
      </template>
    </div>
  </section>
</template>
