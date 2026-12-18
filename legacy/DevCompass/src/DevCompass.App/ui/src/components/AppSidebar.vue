<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue';
import { RouterLink, useRoute, useRouter } from 'vue-router';
import {
  ChevronDown,
  ChevronRight,
  Clock,
  Compass,
  FolderGit2,
  Home,
  Menu,
  Moon,
  PanelLeftClose,
  PanelLeftOpen,
  Pencil,
  Play,
  Plus,
  Search,
  Settings,
  ShieldAlert,
  ShieldCheck,
  Star,
  Sun,
  X
} from '@lucide/vue';
import { useCompassStore } from '../stores/compassStore';
import { useRunsStore } from '../stores/runsStore';
import { useSystemStore } from '../stores/systemStore';

const SIDEBAR_COLLAPSED_KEY = 'devcompass.ui.sidebarCollapsed';
const RECENT_COLLAPSED_KEY = 'devcompass.ui.recentProjectsCollapsed';

const route = useRoute();
const router = useRouter();
const compassStore = useCompassStore();
const runsStore = useRunsStore();
const systemStore = useSystemStore();

function readBoolPref(key: string, fallback: boolean): boolean {
  try {
    const raw = window.localStorage.getItem(key);
    if (raw === 'true') return true;
    if (raw === 'false') return false;
  } catch {
    // Ignore storage access errors.
  }
  return fallback;
}

function writeBoolPref(key: string, value: boolean): void {
  try {
    window.localStorage.setItem(key, String(value));
  } catch {
    // Ignore storage access errors.
  }
}

const isCollapsed = ref<boolean>(readBoolPref(SIDEBAR_COLLAPSED_KEY, false));
const recentCollapsed = ref<boolean>(readBoolPref(RECENT_COLLAPSED_KEY, false));
const mobileOpen = ref(false);
const mobileMenuBtnRef = ref<HTMLButtonElement | null>(null);

const recentProjects = computed(() => compassStore.recentApps.slice(0, 5));

const isAddWorkspaceActive = computed(() => route.path === '/editor' && route.query.new === '1');
const isEditWorkspaceActive = computed(() => route.path === '/editor' && route.query.new !== '1');
const editWorkspaceTo = computed(() =>
  compassStore.selectedApp ? `/editor?appId=${encodeURIComponent(compassStore.selectedApp.id)}` : '/editor'
);

function toggleSidebarCollapsed(): void {
  isCollapsed.value = !isCollapsed.value;
  writeBoolPref(SIDEBAR_COLLAPSED_KEY, isCollapsed.value);
}

function toggleRecentCollapsed(): void {
  recentCollapsed.value = !recentCollapsed.value;
  writeBoolPref(RECENT_COLLAPSED_KEY, recentCollapsed.value);
}

function closeMobileDrawer(restoreFocus = false): void {
  if (!mobileOpen.value) return;
  mobileOpen.value = false;
  if (restoreFocus) {
    mobileMenuBtnRef.value?.focus();
  }
}

async function selectWorkspace(appId: string): Promise<void> {
  await compassStore.selectApplication(appId);
  closeMobileDrawer();
  if (route.path !== '/') {
    await router.push('/');
  }
}

function openSearch(): void {
  closeMobileDrawer();
  compassStore.searchOpen = true;
}

function workspaceMonogram(name: string): string {
  const words = name.trim().split(/\s+/).filter(Boolean);
  if (words.length >= 2) {
    return `${words[0][0]}${words[1][0]}`.toUpperCase();
  }
  return (words[0] ?? '?').slice(0, 2).toUpperCase();
}

function handleEscape(event: KeyboardEvent): void {
  if (event.key === 'Escape' && mobileOpen.value) {
    closeMobileDrawer(true);
  }
}

watch(
  () => route.fullPath,
  () => {
    closeMobileDrawer();
  }
);

onMounted(() => {
  window.addEventListener('keydown', handleEscape);
});

onUnmounted(() => {
  window.removeEventListener('keydown', handleEscape);
});
</script>

<template>
  <header class="dc-mobile-topbar d-lg-none">
    <div class="d-flex align-items-center gap-2">
      <button
        ref="mobileMenuBtnRef"
        type="button"
        class="dc-icon-btn"
        aria-label="Open navigation menu"
        aria-controls="app-sidebar"
        :aria-expanded="mobileOpen"
        @click="mobileOpen = true"
      >
        <Menu :size="19" aria-hidden="true" />
      </button>
      <RouterLink to="/" class="dc-brand-link">
        <Compass :size="20" aria-hidden="true" class="dc-brand-icon" />
        <span>DevCompass</span>
      </RouterLink>
    </div>

    <div class="d-flex align-items-center gap-1">
      <button
        type="button"
        class="dc-icon-btn"
        aria-label="Search (Ctrl+K)"
        title="Search (Ctrl+K)"
        @click="openSearch()"
      >
        <Search :size="18" aria-hidden="true" />
      </button>
      <button
        type="button"
        class="dc-icon-btn"
        :aria-label="compassStore.state.theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme'"
        :title="compassStore.state.theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme'"
        @click="compassStore.toggleTheme()"
      >
        <Sun v-if="compassStore.state.theme === 'dark'" :size="18" aria-hidden="true" />
        <Moon v-else :size="18" aria-hidden="true" />
      </button>
    </div>
  </header>

  <div
    v-if="mobileOpen"
    class="dc-sidebar-backdrop d-lg-none"
    aria-hidden="true"
    @click="closeMobileDrawer(true)"
  />

  <aside
    id="app-sidebar"
    class="dc-sidebar"
    :class="{ 'is-collapsed': isCollapsed, 'is-mobile-open': mobileOpen }"
    aria-label="Workspace sidebar"
  >
    <div class="dc-sidebar-header">
      <RouterLink
        to="/"
        class="dc-brand-link"
        :title="isCollapsed ? 'DevCompass' : undefined"
        :aria-label="isCollapsed ? 'DevCompass Home' : undefined"
        @click="closeMobileDrawer()"
      >
        <Compass :size="21" aria-hidden="true" class="dc-brand-icon" />
        <span v-if="!isCollapsed" class="text-truncate">DevCompass</span>
      </RouterLink>

      <button
        type="button"
        class="dc-icon-btn d-none d-lg-inline-flex"
        :aria-label="isCollapsed ? 'Expand sidebar' : 'Collapse sidebar'"
        :aria-expanded="!isCollapsed"
        :title="isCollapsed ? 'Expand sidebar' : 'Collapse sidebar'"
        @click="toggleSidebarCollapsed()"
      >
        <PanelLeftOpen v-if="isCollapsed" :size="17" aria-hidden="true" />
        <PanelLeftClose v-else :size="17" aria-hidden="true" />
      </button>

      <button
        type="button"
        class="dc-icon-btn d-lg-none"
        aria-label="Close navigation menu"
        @click="closeMobileDrawer(true)"
      >
        <X :size="18" aria-hidden="true" />
      </button>
    </div>

    <div class="dc-sidebar-search-wrap">
      <button
        type="button"
        class="dc-search-trigger"
        :aria-label="isCollapsed ? 'Search (Ctrl+K)' : undefined"
        :title="isCollapsed ? 'Search (Ctrl+K)' : 'Open global search (Ctrl+K)'"
        @click="openSearch()"
      >
        <span class="d-inline-flex align-items-center gap-2 min-w-0">
          <Search :size="15" aria-hidden="true" class="flex-shrink-0" />
          <span v-if="!isCollapsed" class="text-truncate">Search...</span>
        </span>
        <kbd v-if="!isCollapsed">Ctrl+K</kbd>
      </button>
    </div>

    <div class="dc-sidebar-scroll">
      <section aria-labelledby="sidebar-workspaces-heading">
        <div v-if="!isCollapsed" class="dc-sidebar-section-label">
          <span id="sidebar-workspaces-heading">Workspaces</span>
          <span class="small fw-normal">{{ compassStore.applications.length }}</span>
        </div>
        <span v-else id="sidebar-workspaces-heading" class="visually-hidden">Workspaces</span>

        <p v-if="compassStore.applications.length === 0 && !isCollapsed" class="small text-body-secondary px-2 py-1 mb-0">
          No workspaces configured yet.
        </p>

        <ul v-else class="dc-sidebar-list">
          <li
            v-for="app in compassStore.applications"
            :key="app.id"
            class="dc-workspace-row"
            :class="{ 'is-active': !isCollapsed && app.id === compassStore.selectedAppId }"
          >
            <template v-if="!isCollapsed">
              <button
                type="button"
                class="dc-workspace-btn"
                :title="app.name"
                :aria-current="app.id === compassStore.selectedAppId ? 'true' : undefined"
                @click="selectWorkspace(app.id)"
              >
                <FolderGit2 :size="15" aria-hidden="true" class="flex-shrink-0" />
                <span class="dc-workspace-name">{{ app.name }}</span>
              </button>
              <button
                type="button"
                class="dc-fav-btn"
                :class="{ 'is-fav': compassStore.isFavourite(app.id) }"
                :title="compassStore.isFavourite(app.id) ? 'Remove from favourites' : 'Add to favourites'"
                :aria-label="`${compassStore.isFavourite(app.id) ? 'Unfavourite' : 'Favourite'} ${app.name}`"
                :aria-pressed="compassStore.isFavourite(app.id)"
                @click="compassStore.toggleFavourite(app.id)"
              >
                <Star :size="14" :fill="compassStore.isFavourite(app.id) ? 'currentColor' : 'none'" aria-hidden="true" />
              </button>
            </template>

            <button
              v-else
              type="button"
              class="dc-collapsed-workspace-btn"
              :class="{ 'is-active': app.id === compassStore.selectedAppId }"
              :title="`${app.name}${compassStore.isFavourite(app.id) ? ' ★' : ''}`"
              :aria-label="app.name"
              :aria-current="app.id === compassStore.selectedAppId ? 'true' : undefined"
              @click="selectWorkspace(app.id)"
            >
              <span>{{ workspaceMonogram(app.name) }}</span>
            </button>
          </li>
        </ul>
      </section>

      <section
        v-if="!isCollapsed && recentProjects.length > 0"
        class="mt-3 pt-2 border-top"
        aria-label="Recent Projects"
      >
        <button
          type="button"
          class="dc-sidebar-collapse-btn"
          :aria-expanded="!recentCollapsed"
          aria-controls="sidebar-recent-projects"
          @click="toggleRecentCollapsed()"
        >
          <span>Recent Projects</span>
          <ChevronDown v-if="!recentCollapsed" :size="14" aria-hidden="true" />
          <ChevronRight v-else :size="14" aria-hidden="true" />
        </button>

        <ul v-if="!recentCollapsed" id="sidebar-recent-projects" class="dc-sidebar-list">
          <li
            v-for="app in recentProjects"
            :key="`rec-${app.id}`"
            class="dc-workspace-row"
            :class="{ 'is-active': app.id === compassStore.selectedAppId }"
          >
            <button
              type="button"
              class="dc-workspace-btn"
              :title="app.name"
              :aria-current="app.id === compassStore.selectedAppId ? 'true' : undefined"
              @click="selectWorkspace(app.id)"
            >
              <Clock :size="14" aria-hidden="true" class="flex-shrink-0 opacity-75" />
              <span class="dc-workspace-name">{{ app.name }}</span>
            </button>
          </li>
        </ul>
      </section>
    </div>

    <div class="dc-sidebar-footer">
      <nav aria-label="Primary navigation" class="d-flex flex-column gap-1">
        <RouterLink
          to="/runs"
          class="dc-nav-item"
          :class="{ 'is-active': route.path === '/runs' }"
          :aria-current="route.path === '/runs' ? 'page' : undefined"
          :aria-label="isCollapsed ? 'Runs' : undefined"
          :title="isCollapsed ? 'Runs' : undefined"
          @click="closeMobileDrawer()"
        >
          <Play :size="16" aria-hidden="true" class="flex-shrink-0" />
          <span v-if="!isCollapsed" class="flex-grow-1 text-truncate">Runs</span>
          <span
            v-if="runsStore.activeRunCount > 0"
            class="badge rounded-pill text-bg-success"
            :class="{ 'ms-auto': !isCollapsed }"
          >
            {{ runsStore.activeRunCount }}
          </span>
        </RouterLink>

        <div class="border-top my-1" aria-hidden="true" />

        <RouterLink
          to="/editor?new=1"
          class="dc-nav-item"
          :class="{ 'is-active': isAddWorkspaceActive }"
          :aria-current="isAddWorkspaceActive ? 'page' : undefined"
          :aria-label="isCollapsed ? 'Add Workspace' : undefined"
          :title="isCollapsed ? 'Add Workspace' : undefined"
          @click="closeMobileDrawer()"
        >
          <Plus :size="16" aria-hidden="true" class="flex-shrink-0" />
          <span v-if="!isCollapsed" class="text-truncate">Add Workspace</span>
        </RouterLink>

        <RouterLink
          v-if="compassStore.selectedApp"
          :to="editWorkspaceTo"
          class="dc-nav-item"
          :class="{ 'is-active': isEditWorkspaceActive }"
          :aria-current="isEditWorkspaceActive ? 'page' : undefined"
          :aria-label="isCollapsed ? 'Edit Workspace' : undefined"
          :title="isCollapsed ? `Edit Workspace (${compassStore.selectedApp.name})` : undefined"
          @click="closeMobileDrawer()"
        >
          <Pencil :size="16" aria-hidden="true" class="flex-shrink-0" />
          <span v-if="!isCollapsed" class="text-truncate">Edit Workspace</span>
        </RouterLink>
        <button
          v-else
          type="button"
          class="dc-nav-item is-disabled"
          disabled
          aria-disabled="true"
          :aria-label="isCollapsed ? 'Edit Workspace (select a workspace first)' : undefined"
          title="Select a workspace to edit"
        >
          <Pencil :size="16" aria-hidden="true" class="flex-shrink-0" />
          <span v-if="!isCollapsed" class="text-truncate">Edit Workspace</span>
        </button>

        <RouterLink
          to="/settings"
          class="dc-nav-item"
          :class="{ 'is-active': route.path === '/settings' }"
          :aria-current="route.path === '/settings' ? 'page' : undefined"
          :aria-label="isCollapsed ? 'Settings' : undefined"
          :title="isCollapsed ? 'Settings' : undefined"
          @click="closeMobileDrawer()"
        >
          <Settings :size="16" aria-hidden="true" class="flex-shrink-0" />
          <span v-if="!isCollapsed" class="text-truncate">Settings</span>
        </RouterLink>

        <RouterLink
          to="/"
          class="dc-nav-item"
          :class="{ 'is-active': route.path === '/' }"
          :aria-current="route.path === '/' ? 'page' : undefined"
          :aria-label="isCollapsed ? 'Home' : undefined"
          :title="isCollapsed ? 'Home' : undefined"
          @click="closeMobileDrawer()"
        >
          <Home :size="16" aria-hidden="true" class="flex-shrink-0" />
          <span v-if="!isCollapsed" class="text-truncate">Home</span>
        </RouterLink>
      </nav>

      <div class="dc-sidebar-utility">
        <button
          type="button"
          class="dc-icon-btn w-auto px-2 gap-2"
          :aria-label="compassStore.state.theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme'"
          :title="compassStore.state.theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme'"
          @click="compassStore.toggleTheme()"
        >
          <Sun v-if="compassStore.state.theme === 'dark'" :size="15" aria-hidden="true" />
          <Moon v-else :size="15" aria-hidden="true" />
          <span v-if="!isCollapsed" class="small">
            {{ compassStore.state.theme === 'dark' ? 'Light' : 'Dark' }}
          </span>
        </button>

        <span
          class="dc-session-pill"
          :class="systemStore.tokenPresent ? 'is-ok' : 'is-warn'"
          :title="systemStore.tokenPresent ? 'Session token active' : 'No session token detected'"
        >
          <ShieldCheck v-if="systemStore.tokenPresent" :size="13" aria-hidden="true" />
          <ShieldAlert v-else :size="13" aria-hidden="true" />
          <span v-if="!isCollapsed">{{ systemStore.tokenPresent ? 'Session' : 'No Token' }}</span>
        </span>
      </div>
    </div>
  </aside>
</template>
