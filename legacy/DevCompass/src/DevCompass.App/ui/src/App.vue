<script setup lang="ts">
import { onMounted } from 'vue';
import { RouterView } from 'vue-router';
import AppSidebar from './components/AppSidebar.vue';
import CommandApprovalDialog from './components/CommandApprovalDialog.vue';
import SearchModal from './components/SearchModal.vue';
import { useCompassStore } from './stores/compassStore';
import { useRunsStore } from './stores/runsStore';

const compassStore = useCompassStore();
const runsStore = useRunsStore();

onMounted(() => {
  void compassStore.loadAll();
  void runsStore.refreshRuns();
});
</script>

<template>
  <a href="#main-content" class="visually-hidden-focusable dc-skip-link btn btn-primary btn-sm">
    Skip to main content
  </a>

  <div class="dc-app-shell">
    <AppSidebar />
    <main id="main-content" tabindex="-1" class="dc-main">
      <RouterView />
    </main>
  </div>

  <SearchModal />
  <CommandApprovalDialog />
  <div class="visually-hidden" aria-live="polite" aria-atomic="true">
    {{ compassStore.statusAnnouncement }}
  </div>
</template>
