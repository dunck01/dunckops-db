import { changeLanguage, getLanguage, type Language } from '../lib/i18n';

export function LanguageSelector() {
  return (
    <select aria-label={getLanguage() === 'en' ? 'Language' : 'Idioma'} value={getLanguage()} onChange={event => changeLanguage(event.target.value as Language)} className="max-w-28 rounded border border-white/20 bg-slate-950 px-2 py-2 text-xs text-slate-200">
      <option value="en">English</option>
      <option value="pt-BR">Português</option>
    </select>
  );
}
