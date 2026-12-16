import { english, portuguese } from './translations';

export type Language = 'en' | 'pt-BR';
export const languageKey = 'dunckops.language';

export function languageFromPath(path: string): Language | null {
  return /^\/en(?:\/|$)/i.test(path) ? 'en' : /^\/pt-br(?:\/|$)/i.test(path) ? 'pt-BR' : null;
}

export function getLanguage(): Language {
  const explicit = languageFromPath(window.location.pathname);
  if (explicit) return explicit;
  try {
    const stored = localStorage.getItem(languageKey);
    if (stored === 'en' || stored === 'pt-BR') return stored;
  } catch { /* Storage can be disabled. URL remains authoritative. */ }
  const preferred = navigator.languages?.[0] || navigator.language || 'en';
  return /^pt(?:-|$)/i.test(preferred) ? 'pt-BR' : 'en';
}

export function routePath(path = window.location.pathname): string {
  return path.replace(/^\/(?:en|pt-br)(?=\/|$)/i, '').replace(/\/$/, '') || '/';
}

export function localizedUrl<T extends string | null | undefined>(url: T, language?: Language): T extends string ? string : T;
export function localizedUrl(url: string | null | undefined, language?: Language): string | null | undefined {
  if (url == null) return url;
  const prefix = (language ?? getLanguage()) === 'en' ? '/en' : '/pt-br';
  if (url.startsWith('https://get.dunckops.com')) {
    const target = new URL(url);
    // Bundle distribution is published separately from localized installer pages.
    if (/^\/offline(?:\/|$)/.test(target.pathname) || /\.[a-z0-9]+$/i.test(target.pathname)) return url;
    target.pathname = `${prefix}${routePath(target.pathname) === '/' ? '/' : routePath(target.pathname) + '/'}`;
    return target.href;
  }
  if (url.startsWith(window.location.origin + '/')) url = url.slice(window.location.origin.length);
  if (!url.startsWith('/') || url.startsWith('//')) return url;
  const target = new URL(url, window.location.origin);
  if (/^\/(?:api|assets|screenshots)(?:\/|$)/.test(target.pathname) || /\.[a-z0-9]+$/i.test(target.pathname)) return url;
  return `${prefix}${routePath(target.pathname) === '/' ? '/' : routePath(target.pathname) + (target.pathname.endsWith('/') ? '/' : '')}${target.search}${target.hash}`;
}

export function localizedHref<T extends string | null | undefined>(url: T, language?: Language): T extends string ? string : T;
export function localizedHref(url: string | null | undefined, language?: Language): string | null | undefined {
  const result = localizedUrl(url, language);
  if (result == null) return result;
  if (!result.startsWith('/') || result.startsWith('//')) return result;
  const target = new URL(result, window.location.origin);
  if (['/terms', '/privacy', '/termos', '/privacidade', '/primeiros-passos'].includes(routePath(target.pathname))) target.pathname = target.pathname.replace(/\/?$/, '/');
  return target.pathname + target.search + target.hash;
}

export function initializeLanguage() {
  const language = getLanguage();
  try { localStorage.setItem(languageKey, language); } catch { /* Optional persistence. */ }
  document.documentElement.lang = language;
  if (!languageFromPath(window.location.pathname)) {
    window.history.replaceState(null, '', localizedUrl(window.location.pathname + window.location.search + window.location.hash, language));
  }
}

export function changeLanguage(language: Language) {
  try { localStorage.setItem(languageKey, language); } catch { /* Optional persistence. */ }
  window.location.assign(localizedUrl(window.location.pathname + window.location.search + window.location.hash, language));
}

export function t(text: string): string {
  const decode = (value: string) => value.replaceAll('&amp;', '&').replaceAll('&middot;', '·').replaceAll('&nbsp;', '\u00a0').replaceAll('&lt;', '<').replaceAll('&gt;', '>');
  const key = text.replace(/\s+/g, ' ').trim();
  const translated = getLanguage() === 'pt-BR' ? portuguese[key] : english[key];
  return decode(translated === undefined ? text : text.replace(/\S[\s\S]*\S|\S/, translated));
}
