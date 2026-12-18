<script setup lang="ts">
import { ref, watch } from 'vue';

const props = defineProps<{
  open: boolean;
  title: string;
  message: string;
  confirmLabel?: string;
  danger?: boolean;
}>();

const emit = defineEmits<{
  confirm: [];
  cancel: [];
}>();

const dialogRef = ref<HTMLDialogElement | null>(null);

watch(
  () => props.open,
  (isOpen) => {
    const dialog = dialogRef.value;
    if (!dialog) return;
    if (isOpen && !dialog.open) {
      dialog.showModal();
    } else if (!isOpen && dialog.open) {
      dialog.close();
    }
  }
);
</script>

<template>
  <dialog
    ref="dialogRef"
    class="dc-dialog"
    aria-labelledby="confirm-dialog-title"
    @cancel.prevent="emit('cancel')"
  >
    <div class="p-3 border-bottom d-flex justify-content-between align-items-center">
      <h2 id="confirm-dialog-title" class="h5 mb-0">{{ title }}</h2>
      <button type="button" class="btn-close" aria-label="Close" @click="emit('cancel')" />
    </div>
    <div class="p-3">
      <p class="mb-0">{{ message }}</p>
    </div>
    <div class="p-3 border-top d-flex justify-content-end gap-2">
      <button type="button" class="btn btn-outline-secondary" @click="emit('cancel')">Cancel</button>
      <button
        type="button"
        class="btn"
        :class="danger ? 'btn-danger' : 'btn-primary'"
        @click="emit('confirm')"
      >
        {{ confirmLabel ?? 'Confirm' }}
      </button>
    </div>
  </dialog>
</template>
