import i18next from 'i18next';
import { initReactI18next } from 'react-i18next';
import messages, { portugueseMessages } from './messages';

export type Language = 'en' | 'pt-BR';
const preferenceKey = 'dunckops.language';

export function detectLanguage(): Language {
  const explicit = window.location.pathname.match(/^\/(en|pt-br)(?:\/|$)/i)?.[1].toLowerCase();
  if (explicit) return explicit === 'pt-br' ? 'pt-BR' : 'en';
  try {
    const saved = localStorage.getItem(preferenceKey);
    if (saved === 'en' || saved === 'pt-BR') return saved;
  } catch { /* Storage can be blocked by browser policy. */ }
  const preferred = navigator.languages?.[0] || navigator.language || 'en';
  return /^pt(?:-|$)/i.test(preferred) ? 'pt-BR' : 'en';
}

export const language = detectLanguage();
export const locale = language === 'en' ? 'en-US' : 'pt-BR';
export const languagePrefix = language === 'en' ? '/en' : '/pt-br';

export function localizedPath(path: string, target: Language = language): string {
  const prefix = target === 'en' ? '/en' : '/pt-br';
  return prefix + (path.replace(/^\/(en|pt-br)(?=\/|[?#]|$)/i, '') || '/');
}

export function selectLanguage(target: Language): void {
  try { localStorage.setItem(preferenceKey, target); } catch { /* URL remains authoritative. */ }
  window.location.assign(localizedPath(window.location.pathname, target) + window.location.search + window.location.hash);
}

export function initializeLanguageRoutes(): void {
  document.documentElement.lang = language;
  try { localStorage.setItem(preferenceKey, language); } catch { /* Optional preference persistence. */ }
  if (!/^\/(en|pt-br)(?:\/|$)/i.test(window.location.pathname)
    && !/^\/(?:api|assets|hubs)(?:\/|$)/i.test(window.location.pathname)
    && !/\.[a-z0-9]+$/i.test(window.location.pathname)) {
    window.history.replaceState(window.history.state, '', localizedPath(window.location.pathname) + window.location.search + window.location.hash);
  }
}

void i18next.use(initReactI18next).init({
  lng: language,
  fallbackLng: 'pt-BR',
  initImmediate: false,
  keySeparator: false,
  nsSeparator: false,
  interpolation: { escapeValue: false },
  resources: {
    en: { translation: messages },
    'pt-BR': { translation: { ...Object.fromEntries(Object.keys(messages).map((key) => [key, key])), ...portugueseMessages } },
  },
});

export function t(key: string, values?: Record<string, unknown>): string {
  return String(i18next.t(key, values));
}
