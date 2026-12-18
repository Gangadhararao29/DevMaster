<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue';
import {
  AlertCircle,
  ArrowLeft,
  BookOpen,
  Check,
  Copy,
  FileCode2,
  FileQuestion,
  FileText,
  FolderOpen,
  FolderX,
  ListTree,
  RefreshCw
} from '@lucide/vue';
import * as actionsApi from '../api/actionsApi';
import { ApiError } from '../api/client';
import { formatError, useCompassStore } from '../stores/compassStore';
import type { RepositoryReadmeResponse } from '../types/actions';
import type { RepositoryRecord } from '../types/config';
import {
  renderSafeMarkdownFragment,
  replaceImageWithFallback,
  type ReadmeHeading
} from '../utils/readmeRenderer';

type ReadmeMode = 'preview' | 'source' | 'outline' | 'raw';

const props = defineProps<{
  repository: RepositoryRecord | null;
  effectivePath: string;
}>();

const emit = defineEmits<{
  openRepoFolder: [repositoryId: string];
}>();

const store = useCompassStore();
const activeMode = ref<ReadmeMode>('preview');
const loading = ref(false);
const readme = ref<RepositoryReadmeResponse | null>(null);
const errorState = ref<{ kind: 'missing-readme' | 'missing-dir' | 'error'; title: string; detail: string } | null>(null);
const currentRelativePath = ref<string | undefined>(undefined);
const localLinkNotice = ref<string | null>(null);
const copiedSource = ref(false);

const paneBodyRef = ref<HTMLDivElement | null>(null);
const previewHostRef = ref<HTMLDivElement | null>(null);
const headings = ref<ReadmeHeading[]>([]);

const cache = new Map<string, RepositoryReadmeResponse>();
const assetCache = new Map<string, string>();
let activeRequestSeq = 0;

const modes: Array<{ id: ReadmeMode; label: string; icon: typeof BookOpen }> = [
  { id: 'preview', label: 'Preview', icon: BookOpen },
  { id: 'source', label: 'Source', icon: FileCode2 },
  { id: 'outline', label: 'Outline', icon: ListTree },
  { id: 'raw', label: 'Raw', icon: FileText }
];

const hasRepositoryPath = computed(() => Boolean(props.effectivePath && props.effectivePath.trim().length > 0));
const isViewingSubDoc = computed(
  () => Boolean(currentRelativePath.value && readme.value && readme.value.relativePath.toLowerCase() !== 'readme.md')
);
const minHeadingLevel = computed(() =>
  headings.value.length > 0 ? Math.min(...headings.value.map((h) => h.level)) : 1
);

function cacheKey(repoId: string, relPath?: string): string {
  return `${repoId}::${(relPath ?? '').toLowerCase()}`;
}

async function loadReadme(forceRefresh = false, targetPath?: string, pendingAnchorSlug?: string): Promise<void> {
  const repo = props.repository;
  const seq = ++activeRequestSeq;
  localLinkNotice.value = null;

  if (!repo || !hasRepositoryPath.value) {
    readme.value = null;
    headings.value = [];
    errorState.value = null;
    loading.value = false;
    return;
  }

  const key = cacheKey(repo.id, targetPath);
  if (forceRefresh) {
    cache.delete(key);
    if (!targetPath) {
      for (const k of Array.from(cache.keys())) {
        if (k.startsWith(`${repo.id}::`)) cache.delete(k);
      }
      for (const k of Array.from(assetCache.keys())) {
        if (k.startsWith(`${repo.id}::`)) assetCache.delete(k);
      }
    }
  } else {
    const cached = cache.get(key);
    if (cached) {
      readme.value = cached;
      errorState.value = null;
      loading.value = false;
      await renderPreviewAndOutline(pendingAnchorSlug);
      return;
    }
  }

  loading.value = true;
  errorState.value = null;

  try {
    const data = await actionsApi.getRepositoryReadme(repo.id, targetPath);
    if (seq !== activeRequestSeq) return;
    cache.set(key, data);
    readme.value = data;
    await renderPreviewAndOutline(pendingAnchorSlug);
  } catch (err) {
    if (seq !== activeRequestSeq) return;
    readme.value = null;
    headings.value = [];

    if (err instanceof ApiError && err.status === 404) {
      const isMissingDir = err.title.toLowerCase().includes('folder');
      errorState.value = {
        kind: isMissingDir ? 'missing-dir' : 'missing-readme',
        title: err.title,
        detail: err.message
      };
    } else {
      errorState.value = {
        kind: 'error',
        title: err instanceof ApiError ? err.title : 'Failed to load README',
        detail: formatError(err, 'Could not read repository README.')
      };
    }
  } finally {
    if (seq === activeRequestSeq) {
      loading.value = false;
    }
  }
}

async function renderPreviewAndOutline(pendingAnchorSlug?: string): Promise<void> {
  const doc = readme.value;
  const repo = props.repository;
  if (!doc || !repo || doc.isEmpty) {
    headings.value = [];
    if (previewHostRef.value) {
      previewHostRef.value.replaceChildren();
    }
    return;
  }

  const renderSeq = activeRequestSeq;
  const rendered = renderSafeMarkdownFragment(doc.content, doc.relativePath);
  headings.value = rendered.headings;

  await nextTick();
  if (renderSeq !== activeRequestSeq) return;

  if (activeMode.value === 'preview' && previewHostRef.value) {
    previewHostRef.value.replaceChildren(rendered.fragment);

    if (pendingAnchorSlug) {
      scrollToSlug(pendingAnchorSlug);
    } else if (paneBodyRef.value) {
      paneBodyRef.value.scrollTop = 0;
    }

    // Hydrate safe relative images via authenticated API -> data URL
    for (const pending of rendered.pendingImages) {
      void hydrateRelativeImage(repo.id, pending.elementId, pending.relativePath, pending.alt, renderSeq);
    }
  }
}

async function hydrateRelativeImage(
  repoId: string,
  elementId: string,
  relativePath: string,
  alt: string,
  renderSeq: number
): Promise<void> {
  const img = previewHostRef.value?.querySelector(`img[data-readme-asset-id="${elementId}"]`);
  if (!img) return;

  const key = cacheKey(repoId, relativePath);
  try {
    let dataUrl = assetCache.get(key);
    if (!dataUrl) {
      dataUrl = await actionsApi.getRepositoryReadmeAssetDataUrl(repoId, relativePath);
      assetCache.set(key, dataUrl);
    }
    if (renderSeq !== activeRequestSeq) return;
    const currentImg = previewHostRef.value?.querySelector(`img[data-readme-asset-id="${elementId}"]`);
    if (currentImg) {
      currentImg.setAttribute('src', dataUrl);
    }
  } catch {
    if (renderSeq !== activeRequestSeq) return;
    const currentImg = previewHostRef.value?.querySelector(`img[data-readme-asset-id="${elementId}"]`);
    if (currentImg) {
      replaceImageWithFallback(currentImg, `Image unavailable (${alt})`);
    }
  }
}

function scrollToHeadingId(id: string): void {
  const el = previewHostRef.value?.querySelector(`#${CSS.escape(id)}`);
  if (el instanceof HTMLElement) {
    el.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }
}

function scrollToSlug(slug: string): void {
  const el = previewHostRef.value?.querySelector(`[data-readme-slug="${CSS.escape(slug)}"]`);
  if (el instanceof HTMLElement) {
    el.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }
}

async function navigateToHeading(heading: ReadmeHeading): Promise<void> {
  if (activeMode.value !== 'preview') {
    activeMode.value = 'preview';
    await renderPreviewAndOutline();
    await nextTick();
  }
  scrollToHeadingId(heading.id);
}

function handlePreviewClick(event: MouseEvent): void {
  const target = event.target as HTMLElement | null;
  const anchor = target?.closest('a');
  if (!anchor) return;

  const anchorSlug = anchor.getAttribute('data-readme-anchor');
  if (anchorSlug) {
    event.preventDefault();
    scrollToSlug(anchorSlug);
    return;
  }

  const docPath = anchor.getAttribute('data-readme-doc');
  if (docPath) {
    event.preventDefault();
    const docHash = anchor.getAttribute('data-readme-doc-hash') ?? undefined;
    currentRelativePath.value = docPath;
    void loadReadme(false, docPath, docHash);
    return;
  }

  const unsupportedLocal = anchor.getAttribute('data-readme-local-unsupported');
  if (unsupportedLocal) {
    event.preventDefault();
    localLinkNotice.value = `Local path '${unsupportedLocal}' cannot be opened directly in the Markdown viewer.`;
  }
}

function backToMainReadme(): void {
  currentRelativePath.value = undefined;
  void loadReadme(false, undefined);
}

async function copySource(): Promise<void> {
  if (!readme.value) return;
  try {
    await navigator.clipboard.writeText(readme.value.content);
    copiedSource.value = true;
    store.announce('Copied README source to clipboard.');
    window.setTimeout(() => {
      copiedSource.value = false;
    }, 1500);
  } catch {
    store.announce('Clipboard copy failed.');
  }
}

watch(
  () => [props.repository?.id ?? '', props.effectivePath] as const,
  () => {
    currentRelativePath.value = undefined;
    void loadReadme(false, undefined);
  },
  { immediate: true }
);

watch(activeMode, async (nextMode) => {
  if (nextMode === 'preview' && readme.value && !readme.value.isEmpty) {
    await renderPreviewAndOutline();
  }
});
</script>

<template>
  <section class="dc-pane d-flex flex-column" aria-labelledby="readme-panel-heading">
    <div class="dc-pane-header">
      <div class="d-flex flex-wrap align-items-center justify-content-between gap-2">
        <div class="d-flex align-items-center gap-2 min-w-0">
          <BookOpen :size="16" aria-hidden="true" class="dc-pane-icon flex-shrink-0" />
          <h2 id="readme-panel-heading" class="h6 mb-0 text-truncate">
            {{ readme ? readme.relativePath : repository ? `${repository.name} — README` : 'README' }}
          </h2>
          <button
            v-if="isViewingSubDoc"
            type="button"
            class="btn btn-outline-secondary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
            @click="backToMainReadme()"
          >
            <ArrowLeft :size="12" aria-hidden="true" />
            <span>README.md</span>
          </button>
        </div>

        <div class="d-flex flex-wrap align-items-center gap-2">
          <div class="btn-group btn-group-sm" role="tablist" aria-label="README view mode">
            <button
              v-for="mode in modes"
              :key="mode.id"
              type="button"
              role="tab"
              class="btn btn-outline-secondary d-inline-flex align-items-center gap-1 py-0 px-2"
              :class="{ active: activeMode === mode.id }"
              :aria-selected="activeMode === mode.id"
              :disabled="!repository"
              @click="activeMode = mode.id"
            >
              <component :is="mode.icon" :size="12" aria-hidden="true" />
              <span>{{ mode.label }}</span>
            </button>
          </div>

          <button
            v-if="activeMode === 'source' && readme && !readme.isEmpty"
            type="button"
            class="btn btn-outline-secondary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
            aria-label="Copy Markdown source"
            title="Copy Markdown source"
            @click="copySource()"
          >
            <Check v-if="copiedSource" :size="13" aria-hidden="true" />
            <Copy v-else :size="13" aria-hidden="true" />
            <span>{{ copiedSource ? 'Copied' : 'Copy' }}</span>
          </button>

          <button
            type="button"
            class="btn btn-outline-secondary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
            :disabled="!repository || !hasRepositoryPath || loading"
            title="Refresh README"
            aria-label="Refresh README"
            @click="loadReadme(true, currentRelativePath)"
          >
            <RefreshCw :size="13" :class="{ 'dc-spin': loading }" aria-hidden="true" />
          </button>
        </div>
      </div>
    </div>

    <div ref="paneBodyRef" class="dc-pane-body">
      <div
        v-if="localLinkNotice && repository"
        class="alert alert-info py-2 px-3 small d-flex flex-wrap align-items-center justify-content-between gap-2 mb-3"
        role="status"
      >
        <span>{{ localLinkNotice }}</span>
        <div class="d-flex gap-2">
          <button
            type="button"
            class="btn btn-outline-primary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
            @click="emit('openRepoFolder', repository.id)"
          >
            <FolderOpen :size="12" aria-hidden="true" />
            <span>Open Repo Folder</span>
          </button>
          <button type="button" class="btn-close btn-sm" aria-label="Dismiss notice" @click="localLinkNotice = null" />
        </div>
      </div>

      <div v-if="!repository" class="dc-empty-state">
        <BookOpen :size="24" aria-hidden="true" class="mb-2 opacity-75" />
        <p class="fw-semibold mb-1">No repository selected</p>
        <p class="small text-body-secondary mb-0">
          Select or add a repository above to inspect its documentation and workspace actions.
        </p>
      </div>

      <div v-else-if="!hasRepositoryPath" class="dc-empty-state">
        <FolderX :size="24" aria-hidden="true" class="mb-2 text-warning" />
        <p class="fw-semibold mb-1">Repository local path not configured</p>
        <p class="small text-body-secondary mb-0">
          Set a local folder path for <strong>{{ repository.name }}</strong> in the Editor or Settings to view its README.
        </p>
      </div>

      <div v-else-if="loading" class="dc-empty-state" role="status">
        <RefreshCw :size="22" class="mb-2 dc-spin dc-pane-icon" aria-hidden="true" />
        <p class="fw-semibold mb-1">Loading README...</p>
        <p class="small text-body-secondary mb-0">Reading repository documentation securely.</p>
      </div>

      <div v-else-if="errorState" class="dc-empty-state" role="status">
        <FolderX v-if="errorState.kind === 'missing-dir'" :size="24" aria-hidden="true" class="mb-2 text-warning" />
        <FileQuestion v-else-if="errorState.kind === 'missing-readme'" :size="24" aria-hidden="true" class="mb-2 opacity-75" />
        <AlertCircle v-else :size="24" aria-hidden="true" class="mb-2 text-danger" />

        <p class="fw-semibold mb-1">{{ errorState.title }}</p>
        <p class="small text-body-secondary mb-3">{{ errorState.detail }}</p>

        <div class="d-flex flex-wrap gap-2 justify-content-center">
          <button
            v-if="isViewingSubDoc"
            type="button"
            class="btn btn-outline-primary btn-sm"
            @click="backToMainReadme()"
          >
            Back to README.md
          </button>
          <button
            type="button"
            class="btn btn-outline-secondary btn-sm"
            @click="loadReadme(true, currentRelativePath)"
          >
            Retry
          </button>
          <button
            v-if="errorState.kind === 'missing-readme'"
            type="button"
            class="btn btn-outline-secondary btn-sm d-inline-flex align-items-center gap-1"
            @click="emit('openRepoFolder', repository.id)"
          >
            <FolderOpen :size="13" aria-hidden="true" />
            <span>Open Repo Folder</span>
          </button>
        </div>
      </div>

      <div v-else-if="readme && readme.isEmpty" class="dc-empty-state">
        <FileText :size="24" aria-hidden="true" class="mb-2 opacity-75" />
        <p class="fw-semibold mb-1">{{ readme.fileName }} is empty</p>
        <p class="small text-body-secondary mb-0">
          This file exists in the repository root, but currently has no text content.
        </p>
      </div>

      <template v-else-if="readme">
        <div
          v-show="activeMode === 'preview'"
          ref="previewHostRef"
          class="dc-readme-prose"
          @click="handlePreviewClick"
        />

        <div v-if="activeMode === 'source'" class="dc-readme-source-wrap">
          <pre class="dc-readme-pre"><code>{{ readme.content }}</code></pre>
        </div>

        <div v-else-if="activeMode === 'outline'">
          <div v-if="headings.length === 0" class="dc-empty-state">
            <ListTree :size="24" aria-hidden="true" class="mb-2 opacity-75" />
            <p class="fw-semibold mb-1">No headings found</p>
            <p class="small text-body-secondary mb-0">
              {{ readme.fileName }} does not contain Markdown headings.
            </p>
          </div>
          <nav v-else aria-label="Document outline">
            <ul class="dc-readme-outline-list">
              <li
                v-for="h in headings"
                :key="h.id"
                :style="{ paddingInlineStart: `${Math.max(0, h.level - minHeadingLevel) * 1}rem` }"
              >
                <button
                  type="button"
                  class="dc-readme-outline-btn"
                  @click="navigateToHeading(h)"
                >
                  <span class="dc-readme-outline-level">H{{ h.level }}</span>
                  <span class="text-truncate">{{ h.text }}</span>
                </button>
              </li>
            </ul>
          </nav>
        </div>

        <div v-else-if="activeMode === 'raw'" class="dc-readme-source-wrap">
          <pre class="dc-readme-raw">{{ readme.content }}</pre>
        </div>
      </template>
    </div>
  </section>
</template>
