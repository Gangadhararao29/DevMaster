const SESSION_TOKEN_KEY = 'devcompass.session.token';

// Per DevCompass.md §6: the host launches with #token=<32-byte random token>.
// The UI stores it in sessionStorage for the browser tab, strips it from the URL,
// and attaches it as X-DevCompass-Token on every /api request.
export function bootstrapSessionToken(): string | null {
  const hash = window.location.hash;
  if (hash && hash.length > 1) {
    const params = new URLSearchParams(hash.slice(1));
    const tokenFromHash = params.get('token');
    if (tokenFromHash) {
      window.sessionStorage.setItem(SESSION_TOKEN_KEY, tokenFromHash);
      params.delete('token');
      const remaining = params.toString();
      const nextUrl = `${window.location.pathname}${window.location.search}${remaining ? `#${remaining}` : ''}`;
      window.history.replaceState(null, '', nextUrl);
      return tokenFromHash;
    }
  }

  return window.sessionStorage.getItem(SESSION_TOKEN_KEY);
}

export function getSessionToken(): string | null {
  return window.sessionStorage.getItem(SESSION_TOKEN_KEY);
}

export function hasSessionToken(): boolean {
  const token = getSessionToken();
  return token !== null && token.length > 0;
}
