<script setup lang="ts">
import { ref, watch } from 'vue';
import { useRouter } from 'vue-router';
import { useRunsStore } from '../stores/runsStore';

const runsStore = useRunsStore();
const router = useRouter();
const dialogRef = ref<HTMLDialogElement | null>(null);

watch(
  () => runsStore.approvalPrompt,
  (prompt) => {
    const dialog = dialogRef.value;
    if (!dialog) return;
    if (prompt && !dialog.open) {
      dialog.showModal();
    } else if (!prompt && dialog.open) {
      dialog.close();
    }
  }
);

async function approveAndRun(): Promise<void> {
  const started = await runsStore.confirmApprovalAndStart();
  if (started) {
    await router.push('/runs');
  }
}
</script>

<template>
  <dialog
    ref="dialogRef"
    class="dc-dialog"
    aria-labelledby="approval-dialog-title"
    @cancel.prevent="runsStore.cancelApproval()"
  >
    <div v-if="runsStore.approvalPrompt" class="p-3">
      <div class="d-flex justify-content-between align-items-center border-bottom pb-2 mb-3">
        <h2 id="approval-dialog-title" class="h5 mb-0">Approve Command</h2>
        <button type="button" class="btn-close" aria-label="Close" @click="runsStore.cancelApproval()" />
      </div>

      <p class="small text-body-secondary mb-2">
        Review the command and working folder before running. DevCompass will re-prompt if the command or folder changes.
      </p>

      <div class="mb-2">
        <div class="small fw-semibold">Command</div>
        <pre class="p-2 rounded bg-body-tertiary border small mb-0 text-break">{{ runsStore.approvalPrompt.commandDisplay }}</pre>
      </div>

      <div class="mb-3">
        <div class="small fw-semibold">Working Folder</div>
        <pre class="p-2 rounded bg-body-tertiary border small mb-0 text-break">{{ runsStore.approvalPrompt.workingDirectory }}</pre>
      </div>

      <div class="d-flex justify-content-end gap-2 border-top pt-2">
        <button type="button" class="btn btn-outline-secondary" @click="runsStore.cancelApproval()">Cancel</button>
        <button type="button" class="btn btn-primary" @click="approveAndRun()">Approve &amp; Run</button>
      </div>
    </div>
  </dialog>
</template>
