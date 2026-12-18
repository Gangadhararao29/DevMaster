<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { RouterLink } from 'vue-router';
import { AlertTriangle, CheckCircle2, Laptop, Settings, XCircle } from '@lucide/vue';
import type { ToolInfo } from '../types/actions';
import type { RepositoryRecord } from '../types/config';

export type IdePickerMode = 'select' | 'unavailable' | 'change';

const props = defineProps<{
  open: boolean;
  mode: IdePickerMode;
  repository: RepositoryRecord | null;
  ideTools: ToolInfo[];
  configuredIdeName: string;
  configuredIdeNote: string | null;
  saving?: boolean;
}>();

const emit = defineEmits<{
  launch: [payload: { ideId: string; saveAsDefault: boolean }];
  savePreference: [ideId: string];
  close: [];
}>();

const dialogRef = ref<HTMLDialogElement | null>(null);
const selectedIde = ref<string>('');
const saveAsDefault = ref<boolean>(true);

const availableTools = computed(() => props.ideTools.filter((t) => t.available));
const hasAnyAvailable = computed(() => availableTools.value.length > 0);
const selectedTool = computed(() => props.ideTools.find((t) => t.id === selectedIde.value) ?? null);

watch(
  () => props.open,
  (isOpen) => {
    const dialog = dialogRef.value;
    if (isOpen) {
      const currentIde = props.repository?.ide ?? '';
      const currentAvailable = props.ideTools.find((t) => t.id === currentIde && t.available);
      const firstAvailable = availableTools.value[0]?.id ?? '';
      selectedIde.value = currentAvailable?.id ?? firstAvailable;
      saveAsDefault.value = props.mode === 'unavailable' || (props.mode === 'select' && currentIde === '');

      if (dialog && !dialog.open) {
        dialog.showModal();
      }
    } else if (dialog && dialog.open) {
      dialog.close();
    }
  }
);

const dialogTitle = computed(() => {
  if (props.mode === 'unavailable') {
    return `${props.configuredIdeName} Unavailable`;
  }
  if (props.mode === 'change') {
    return `IDE Options — ${props.repository?.name ?? 'Repository'}`;
  }
  return `Choose IDE — ${props.repository?.name ?? 'Repository'}`;
});
</script>

<template>
  <dialog
    ref="dialogRef"
    class="dc-dialog"
    aria-labelledby="ide-picker-title"
    @cancel.prevent="emit('close')"
  >
    <div class="p-3 border-bottom d-flex justify-content-between align-items-center gap-2">
      <div class="d-flex align-items-center gap-2">
        <Laptop :size="18" aria-hidden="true" class="dc-pane-icon" />
        <h2 id="ide-picker-title" class="h5 mb-0">{{ dialogTitle }}</h2>
      </div>
      <button type="button" class="btn-close" aria-label="Close" @click="emit('close')" />
    </div>

    <div class="p-3 d-flex flex-column gap-3">
      <div v-if="mode === 'unavailable'" class="alert alert-warning mb-0 small d-flex align-items-start gap-2" role="status">
        <AlertTriangle :size="16" aria-hidden="true" class="flex-shrink-0 mt-1" />
        <div>
          <div class="fw-semibold">
            {{ configuredIdeName }} is set as the preferred IDE for {{ repository?.name }}, but it was not found.
          </div>
          <div v-if="configuredIdeNote" class="mt-1">{{ configuredIdeNote }}</div>
          <div class="mt-1">Choose an available alternative below or configure its executable path in Settings.</div>
        </div>
      </div>

      <p v-else-if="mode === 'select'" class="small text-body-secondary mb-0">
        No preferred IDE is active for <strong>{{ repository?.name }}</strong>. Select an IDE to open this repository, and optionally save it as the repository default.
      </p>

      <p v-else class="small text-body-secondary mb-0">
        Open <strong>{{ repository?.name }}</strong> with an available IDE or update this repository's preferred IDE.
      </p>

      <div v-if="!hasAnyAvailable" class="alert alert-info mb-0 small">
        No supported IDEs (Visual Studio, VS Code, or SSMS) were detected on this machine. Configure manual tool paths in Settings.
      </div>

      <div class="d-flex flex-column gap-2" role="radiogroup" aria-label="Available IDEs">
        <label
          v-for="tool in ideTools"
          :key="tool.id"
          class="border rounded p-2 d-flex align-items-center justify-content-between gap-2"
          :class="[
            selectedIde === tool.id ? 'border-primary bg-body-tertiary' : '',
            !tool.available ? 'opacity-75' : 'cursor-pointer'
          ]"
        >
          <span class="d-flex align-items-center gap-2">
            <input
              v-model="selectedIde"
              type="radio"
              name="ide-choice"
              :value="tool.id"
              :disabled="!tool.available"
              class="form-check-input mt-0"
            />
            <span>
              <span class="fw-semibold d-block small">
                {{ tool.displayName }}
                <span v-if="repository?.ide === tool.id" class="badge text-bg-primary ms-1">Current Default</span>
              </span>
              <span v-if="tool.version || tool.note" class="small text-body-secondary">
                {{ tool.version || tool.note }}
              </span>
            </span>
          </span>

          <span
            class="badge d-inline-flex align-items-center gap-1"
            :class="tool.available ? 'text-bg-success' : 'text-bg-secondary'"
          >
            <CheckCircle2 v-if="tool.available" :size="12" aria-hidden="true" />
            <XCircle v-else :size="12" aria-hidden="true" />
            <span>{{ tool.available ? 'Available' : 'Unavailable' }}</span>
          </span>
        </label>
      </div>

      <div v-if="hasAnyAvailable" class="form-check">
        <input
          id="ide-save-default-check"
          v-model="saveAsDefault"
          type="checkbox"
          class="form-check-input"
        />
        <label for="ide-save-default-check" class="form-check-label small">
          {{ mode === 'unavailable' ? 'Update preferred IDE for this repository' : 'Save as preferred IDE for this repository' }}
        </label>
      </div>
    </div>

    <div class="p-3 border-top d-flex flex-wrap justify-content-between align-items-center gap-2">
      <div class="d-flex flex-wrap gap-2">
        <RouterLink
          to="/settings"
          class="btn btn-outline-secondary btn-sm d-inline-flex align-items-center gap-1"
          @click="emit('close')"
        >
          <Settings :size="14" aria-hidden="true" />
          <span>Tool Settings</span>
        </RouterLink>
        <button
          v-if="mode === 'change' && repository?.ide && repository.ide !== 'none'"
          type="button"
          class="btn btn-outline-secondary btn-sm"
          :disabled="saving"
          @click="emit('savePreference', 'none')"
        >
          Set to None
        </button>
      </div>

      <div class="d-flex gap-2">
        <button type="button" class="btn btn-outline-secondary btn-sm" @click="emit('close')">Cancel</button>
        <button
          type="button"
          class="btn btn-primary btn-sm"
          :disabled="!selectedTool || !selectedTool.available || saving"
          @click="emit('launch', { ideId: selectedIde, saveAsDefault })"
        >
          {{ saveAsDefault ? 'Open & Save Default' : 'Open IDE' }}
        </button>
      </div>
    </div>
  </dialog>
</template>
