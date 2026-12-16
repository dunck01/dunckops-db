import { t } from '../lib/i18n';
import { useEffect } from 'react';
import { api } from '../lib/api';

export function applyThemeColor(hue: number, saturation: number) {
  const root = document.documentElement;
  
  // Custom OKLCH interpolation for primary colors (replacing defaults)
  root.style.setProperty('--app-primary-50', `oklch(0.96 ${saturation} ${hue})`);
  root.style.setProperty('--app-primary-100', `oklch(0.92 ${saturation} ${hue})`);
  root.style.setProperty('--app-primary-200', `oklch(0.86 ${saturation} ${hue})`);
  root.style.setProperty('--app-primary-300', `oklch(0.78 ${saturation} ${hue})`);
  root.style.setProperty('--app-primary-400', `oklch(0.72 ${saturation} ${hue})`);
  root.style.setProperty('--app-primary-500', `oklch(0.63 ${saturation} ${hue})`);
  root.style.setProperty('--app-primary-600', `oklch(0.53 ${saturation} ${hue})`);
  root.style.setProperty('--app-primary-700', `oklch(0.45 ${saturation} ${hue})`);
  root.style.setProperty('--app-primary-900', `oklch(0.22 ${saturation} ${hue})`);
}

export function ThemeLoader() {
  useEffect(() => {
    // Busca tema local (Company)
    api.get('/theme')
      .then((res) => {
        const data = res.data;
        if (data && data.hue !== undefined && data.saturation !== undefined && data.hue !== null) {
          applyThemeColor(data.hue, data.saturation);
        }
      })
      .catch((err) => {
        console.log(t("Utilizando tema padrão"), err);
      });
  }, []);

  return null;
}
