import { language, selectLanguage, t, type Language } from '../lib/i18n';

export function LanguageSelector() {
  return (
    <select
      aria-label={t('Idioma')}
      value={language}
      onChange={(event) => selectLanguage(event.target.value as Language)}
      className="w-auto shrink-0 rounded-sm border border-white/20 bg-slate-950 px-2 py-2 text-xs text-slate-200 focus:outline-none focus:ring-2 focus:ring-primary-500"
    >
      <option value="en">English</option>
      <option value="pt-BR">Português (BR)</option>
    </select>
  );
}
