import DOMPurify from 'dompurify';
import { marked } from 'marked';

export interface ReadmeHeading {
  id: string;
  slug: string;
  level: number;
  text: string;
}

export interface PendingReadmeImage {
  elementId: string;
  relativePath: string;
  alt: string;
}

export interface RenderedReadmeResult {
  fragment: DocumentFragment;
  headings: ReadmeHeading[];
  pendingImages: PendingReadmeImage[];
}

const ALLOWED_TAGS = [
  'h1',
  'h2',
  'h3',
  'h4',
  'h5',
  'h6',
  'p',
  'br',
  'hr',
  'ul',
  'ol',
  'li',
  'blockquote',
  'pre',
  'code',
  'em',
  'strong',
  'del',
  's',
  'a',
  'img',
  'table',
  'thead',
  'tbody',
  'tr',
  'th',
  'td',
  'input'
];

const ALLOWED_ATTR = ['href', 'src', 'alt', 'title', 'align', 'type', 'checked', 'disabled'];

const FORBID_TAGS = ['script', 'style', 'iframe', 'object', 'embed', 'form', 'svg', 'math', 'video', 'audio'];
const FORBID_ATTR = ['style', 'onerror', 'onload', 'onclick', 'onmouseover', 'srcset', 'formaction'];

const TRANSPARENT_PIXEL =
  'data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7';

export function slugifyHeading(text: string): string {
  const cleaned = text
    .trim()
    .toLowerCase()
    .replace(/[^\w\s-]/g, '')
    .replace(/\s+/g, '-')
    .replace(/-+/g, '-')
    .replace(/^-|-$/g, '');
  return cleaned || 'section';
}

export function resolveRepoRelativePath(currentDocPath: string, rawRef: string): string | null {
  const trimmed = rawRef.trim();
  if (!trimmed) return null;

  // Reject scheme-prefixed or protocol-relative / rooted references.
  if (
    /^[a-zA-Z][a-zA-Z0-9+.-]*:/.test(trimmed) ||
    trimmed.startsWith('//') ||
    trimmed.startsWith('/') ||
    trimmed.startsWith('\\')
  ) {
    return null;
  }

  const withoutHash = trimmed.split('#')[0].split('?')[0].trim();
  if (!withoutHash) return null;

  let decoded: string;
  try {
    decoded = decodeURIComponent(withoutHash);
  } catch {
    decoded = withoutHash;
  }

  if (decoded.startsWith('/') || decoded.startsWith('\\') || /^[a-zA-Z]:/.test(decoded)) {
    return null;
  }

  const baseSegments = currentDocPath
    .replace(/\\/g, '/')
    .split('/')
    .filter(Boolean);
  // Drop current filename to get directory segments.
  if (baseSegments.length > 0) {
    baseSegments.pop();
  }

  const stack = [...baseSegments];
  for (const seg of decoded.replace(/\\/g, '/').split('/')) {
    if (!seg || seg === '.') continue;
    if (seg === '..') {
      if (stack.length === 0) {
        return null;
      }
      stack.pop();
    } else {
      stack.push(seg);
    }
  }

  return stack.length > 0 ? stack.join('/') : null;
}

export function extractHeadingsFromMarkdown(markdown: string): ReadmeHeading[] {
  const result = renderSafeMarkdownFragment(markdown, 'README.md');
  return result.headings;
}

export function renderSafeMarkdownFragment(
  markdown: string,
  currentDocRelativePath: string
): RenderedReadmeResult {
  const rawHtml = marked.parse(markdown, {
    gfm: true,
    breaks: false,
    async: false
  }) as string;

  const fragment = DOMPurify.sanitize(rawHtml, {
    ALLOWED_TAGS,
    ALLOWED_ATTR,
    FORBID_TAGS,
    FORBID_ATTR,
    ALLOW_DATA_ATTR: false,
    ALLOW_ARIA_ATTR: false,
    RETURN_DOM_FRAGMENT: true
  }) as DocumentFragment;

  const headings: ReadmeHeading[] = [];
  const slugCounts = new Map<string, number>();

  for (const heading of Array.from(fragment.querySelectorAll('h1, h2, h3, h4, h5, h6'))) {
    const level = Number(heading.tagName.slice(1));
    const text = (heading.textContent ?? '').trim();
    if (!text) continue;
    const baseSlug = slugifyHeading(text);
    const count = slugCounts.get(baseSlug) ?? 0;
    slugCounts.set(baseSlug, count + 1);
    const uniqueSlug = count === 0 ? baseSlug : `${baseSlug}-${count}`;
    const id = `dc-readme-h-${uniqueSlug}`;
    heading.id = id;
    heading.setAttribute('data-readme-slug', uniqueSlug);
    headings.push({ id, slug: uniqueSlug, level, text });
  }

  // Enforce read-only task-list checkboxes only; strip any other input elements.
  for (const input of Array.from(fragment.querySelectorAll('input'))) {
    if (input.getAttribute('type')?.toLowerCase() !== 'checkbox') {
      input.remove();
      continue;
    }
    input.disabled = true;
    input.tabIndex = -1;
    input.setAttribute('aria-hidden', 'true');
  }

  // Sanitize and classify all links.
  for (const anchor of Array.from(fragment.querySelectorAll('a'))) {
    const rawHref = (anchor.getAttribute('href') ?? '').trim();
    if (!rawHref) {
      anchor.removeAttribute('href');
      continue;
    }

    if (rawHref.startsWith('#')) {
      const targetSlug = slugifyHeading(rawHref.slice(1));
      anchor.setAttribute('href', `#${targetSlug}`);
      anchor.setAttribute('data-readme-anchor', targetSlug);
      continue;
    }

    let parsedUrl: URL | null = null;
    try {
      if (/^[a-zA-Z][a-zA-Z0-9+.-]*:/.test(rawHref)) {
        parsedUrl = new URL(rawHref);
      }
    } catch {
      parsedUrl = null;
    }

    if (parsedUrl) {
      if (parsedUrl.protocol === 'http:' || parsedUrl.protocol === 'https:') {
        anchor.setAttribute('href', parsedUrl.href);
        anchor.setAttribute('target', '_blank');
        anchor.setAttribute('rel', 'noopener noreferrer');
      } else {
        // Strip unsafe schemes (javascript:, vbscript:, data:, file:, etc.)
        anchor.removeAttribute('href');
        anchor.classList.add('dc-readme-blocked-link');
      }
      continue;
    }

    // Relative link inside repository
    const [relPart, hashPart] = rawHref.split('#');
    const resolvedRel = resolveRepoRelativePath(currentDocRelativePath, relPart);
    if (resolvedRel && /\.(md|markdown)$/i.test(resolvedRel)) {
      anchor.setAttribute('href', '#');
      anchor.setAttribute('data-readme-doc', resolvedRel);
      if (hashPart) {
        anchor.setAttribute('data-readme-doc-hash', slugifyHeading(hashPart));
      }
    } else {
      anchor.setAttribute('href', '#');
      anchor.setAttribute('data-readme-local-unsupported', resolvedRel ?? rawHref);
      anchor.classList.add('dc-readme-local-link');
    }
  }

  // Sanitize images: defer safe relative repository images, replace external/unsafe ones with clean fallback.
  const pendingImages: PendingReadmeImage[] = [];
  let imageCounter = 0;

  for (const img of Array.from(fragment.querySelectorAll('img'))) {
    const rawSrc = (img.getAttribute('src') ?? '').trim();
    const alt = (img.getAttribute('alt') ?? '').trim() || 'Image';

    if (!rawSrc) {
      replaceImageWithFallback(img, `Image missing (${alt})`);
      continue;
    }

    if (/^[a-zA-Z][a-zA-Z0-9+.-]*:/.test(rawSrc) || rawSrc.startsWith('//')) {
      const label = /^https?:/i.test(rawSrc)
        ? `External image not loaded (${alt})`
        : `Blocked image source (${alt})`;
      replaceImageWithFallback(img, label);
      continue;
    }

    const resolvedImgPath = resolveRepoRelativePath(currentDocRelativePath, rawSrc);
    if (!resolvedImgPath) {
      replaceImageWithFallback(img, `Image blocked outside repository (${alt})`);
      continue;
    }

    const elementId = `dc-readme-img-${++imageCounter}`;
    img.setAttribute('data-readme-asset-id', elementId);
    img.setAttribute('src', TRANSPARENT_PIXEL);
    img.setAttribute('alt', alt);
    img.classList.add('dc-readme-img');
    pendingImages.push({ elementId, relativePath: resolvedImgPath, alt });
  }

  // Wrap tables so wide tables scroll horizontally inside the README pane.
  for (const table of Array.from(fragment.querySelectorAll('table'))) {
    const wrapper = document.createElement('div');
    wrapper.className = 'dc-readme-table-wrap';
    table.parentNode?.insertBefore(wrapper, table);
    wrapper.appendChild(table);
  }

  return { fragment, headings, pendingImages };
}

export function replaceImageWithFallback(img: Element, label: string): void {
  const span = document.createElement('span');
  span.className = 'dc-readme-img-fallback';
  span.textContent = label;
  img.replaceWith(span);
}
