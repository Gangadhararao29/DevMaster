<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue';
import { useRouter } from 'vue-router';
import { Folder, FolderGit2, Layers, Search, Server } from '@lucide/vue';
import { useCompassStore } from '../stores/compassStore';
import { resolvePathUnderRoot } from '../types/config';

interface SearchResultItem {
  key: string;
  category: 'Project' | 'Repository' | 'Folder' | 'Resource';
  title: string;
  subtitle: string;
  appId: string;
  envId?: string;
}

const store = useCompassStore();
const router = useRouter();
const dialogRef = ref<HTMLDialogElement | null>(null);
const inputRef = ref<HTMLInputElement | null>(null);
const listRef = ref<HTMLUListElement | null>(null);
const query = ref('');
const activeIndex = ref(0);

const results = computed<SearchResultItem[]>(() => {
  const q = query.value.trim().toLowerCase();
  const items: SearchResultItem[] = [];

  for (const app of store.applications) {
    const appText = `${app.name} ${app.description} ${app.rootPath ?? ''} ${app.tags.join(' ')} ${app.notes}`.toLowerCase();
    if (!q || appText.includes(q)) {
      items.push({
        key: `app:${app.id}`,
        category: 'Project',
        title: app.name,
        subtitle: app.description || app.rootPath || (app.tags.length ? app.tags.join(', ') : 'Workspace'),
        appId: app.id
      });
    }

    for (const repo of app.repositories) {
      const effectivePath = store.effectiveRepoPath(repo, app.rootPath).path;
      const repoText = `${repo.name} ${repo.type} ${effectivePath} ${repo.gitHubUrl}`.toLowerCase();
      if (!q || repoText.includes(q)) {
        items.push({
          key: `repo:${app.id}:${repo.id}`,
          category: 'Repository',
          title: repo.name,
          subtitle: `${app.name}${repo.type ? ` • ${repo.type}` : ''}${effectivePath ? ` • ${effectivePath}` : ''}`,
          appId: app.id
        });
      }
    }

    for (const folder of app.folders ?? []) {
      const effectiveFolderPath = app.rootPath ? resolvePathUnderRoot(app.rootPath, folder.localPath) : folder.localPath;
      const folderText = `${folder.name} ${folder.kind} ${effectiveFolderPath} ${folder.notes}`.toLowerCase();
      if (!q || folderText.includes(q)) {
        items.push({
          key: `folder:${app.id}:${folder.id}`,
          category: 'Folder',
          title: folder.name,
          subtitle: `${app.name} • ${folder.kind || 'folder'}${effectiveFolderPath ? ` • ${effectiveFolderPath}` : ''}`,
          appId: app.id
        });
      }
    }

    for (const env of app.environments) {
      for (const res of env.resources) {
        const fieldsText = Object.entries(res.fields)
          .map(([k, v]) => `${k} ${v}`)
          .join(' ');
        const resText = `${res.label} ${res.kind} ${fieldsText} ${res.notes} ${env.name}`.toLowerCase();
        if (!q || resText.includes(q)) {
          const summaryField = Object.values(res.fields).find((v) => v.trim().length > 0) ?? res.kind;
          items.push({
            key: `res:${app.id}:${env.id}:${res.id}`,
            category: 'Resource',
            title: res.label,
            subtitle: `${app.name} (${env.name}) • ${res.kind}: ${summaryField}`,
            appId: app.id,
            envId: env.id
          });
        }
      }
    }
  }

  return items.slice(0, 30);
});

const activeOptionId = computed(() => {
  const item = results.value[activeIndex.value];
  return item ? `dc-search-opt-${activeIndex.value}` : undefined;
});

watch(results, (next) => {
  if (next.length === 0) {
    activeIndex.value = 0;
  } else if (activeIndex.value >= next.length) {
    activeIndex.value = 0;
  }
});

watch(query, () => {
  activeIndex.value = 0;
});

watch(
  () => store.searchOpen,
  async (open) => {
    const dialog = dialogRef.value;
    if (!dialog) return;

    if (open) {
      query.value = '';
      activeIndex.value = 0;
      if (!dialog.open) {
        dialog.showModal();
      }
      await nextTick();
      inputRef.value?.focus();
    } else if (dialog.open) {
      dialog.close();
    }
  }
);

function closeModal(): void {
  store.searchOpen = false;
}

async function selectResult(item: SearchResultItem): Promise<void> {
  await store.selectApplication(item.appId, item.envId);
  closeModal();
  if (router.currentRoute.value.path !== '/') {
    await router.push('/');
  }
}

function scrollActiveIntoView(): void {
  void nextTick(() => {
    const opt = listRef.value?.querySelector(`#dc-search-opt-${activeIndex.value}`);
    if (opt instanceof HTMLElement) {
      opt.scrollIntoView({ block: 'nearest' });
    }
  });
}

function handleInputKeydown(event: KeyboardEvent): void {
  if (results.value.length === 0) return;

  if (event.key === 'ArrowDown') {
    event.preventDefault();
    activeIndex.value = (activeIndex.value + 1) % results.value.length;
    scrollActiveIntoView();
  } else if (event.key === 'ArrowUp') {
    event.preventDefault();
    activeIndex.value = (activeIndex.value - 1 + results.value.length) % results.value.length;
    scrollActiveIntoView();
  } else if (event.key === 'Home') {
    event.preventDefault();
    activeIndex.value = 0;
    scrollActiveIntoView();
  } else if (event.key === 'End') {
    event.preventDefault();
    activeIndex.value = results.value.length - 1;
    scrollActiveIntoView();
  } else if (event.key === 'Enter') {
    const selected = results.value[activeIndex.value];
    if (selected) {
      event.preventDefault();
      void selectResult(selected);
    }
  }
}

function handleGlobalKeydown(event: KeyboardEvent): void {
  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') {
    event.preventDefault();
    store.searchOpen = !store.searchOpen;
  }
}

onMounted(() => {
  window.addEventListener('keydown', handleGlobalKeydown);
});

onUnmounted(() => {
  window.removeEventListener('keydown', handleGlobalKeydown);
});
</script>

<template>
  <dialog
    ref="dialogRef"
    class="dc-dialog"
    aria-labelledby="global-search-title"
    @cancel.prevent="closeModal()"
  >
    <div class="p-3 border-bottom d-flex align-items-center justify-content-between gap-2">
      <div class="d-flex align-items-center gap-2">
        <Search :size="18" aria-hidden="true" class="dc-pane-icon" />
        <h2 id="global-search-title" class="h6 mb-0">Search Workspaces, Repositories &amp; Resources</h2>
      </div>
      <button type="button" class="btn-close" aria-label="Close search" @click="closeModal()" />
    </div>

    <div class="p-3">
      <search>
        <label for="global-search-input" class="visually-hidden">Search across DevCompass</label>
        <input
          id="global-search-input"
          ref="inputRef"
          v-model="query"
          type="search"
          class="form-control"
          placeholder="Type project name, repository, server, database, URL, or path..."
          role="combobox"
          aria-autocomplete="list"
          :aria-expanded="results.length > 0"
          aria-controls="global-search-listbox"
          :aria-activedescendant="activeOptionId"
          autocorrect="off"
          autocapitalize="none"
          spellcheck="false"
          @keydown="handleInputKeydown"
        />
      </search>

      <div class="mt-3 overflow-auto" style="max-block-size: 52dvh">
        <p v-if="results.length === 0" class="text-body-secondary small mb-0 p-2">
          No matching workspaces, repositories, folders, or resources found.
        </p>
        <ul
          v-else
          id="global-search-listbox"
          ref="listRef"
          role="listbox"
          aria-label="Search results"
          class="dc-search-list"
        >
          <li
            v-for="(item, idx) in results"
            :id="`dc-search-opt-${idx}`"
            :key="item.key"
            role="option"
            :aria-selected="idx === activeIndex"
          >
            <button
              type="button"
              class="dc-search-option"
              :class="{ 'is-active': idx === activeIndex }"
              @mouseenter="activeIndex = idx"
              @click="selectResult(item)"
            >
              <Layers v-if="item.category === 'Project'" :size="16" aria-hidden="true" class="mt-1 flex-shrink-0 dc-pane-icon" />
              <FolderGit2 v-else-if="item.category === 'Repository'" :size="16" aria-hidden="true" class="mt-1 flex-shrink-0 text-primary" />
              <Folder v-else-if="item.category === 'Folder'" :size="16" aria-hidden="true" class="mt-1 flex-shrink-0 text-warning" />
              <Server v-else :size="16" aria-hidden="true" class="mt-1 flex-shrink-0 text-success" />

              <span class="flex-grow-1 min-w-0">
                <span class="d-flex align-items-center justify-content-between gap-2">
                  <span class="fw-semibold text-truncate">{{ item.title }}</span>
                  <span class="dc-search-category-badge">{{ item.category }}</span>
                </span>
                <span class="d-block small text-body-secondary text-truncate">{{ item.subtitle }}</span>
              </span>
            </button>
          </li>
        </ul>
      </div>
    </div>

    <div class="dc-search-footer">
      <span>{{ results.length }} result{{ results.length === 1 ? '' : 's' }}</span>
      <span class="d-none d-sm-inline">
        <kbd>↑</kbd> <kbd>↓</kbd> Navigate · <kbd>Enter</kbd> Open · <kbd>Esc</kbd> Close
      </span>
    </div>
  </dialog>
</template>
