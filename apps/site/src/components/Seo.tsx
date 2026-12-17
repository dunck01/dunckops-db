import { useEffect } from 'react';
import { getLanguage, localizedHref, routePath } from '../lib/i18n';

export function Seo() {
  useEffect(() => {
    const language = getLanguage();
    const en = language === 'en';
    const path = routePath();
    const homeDescription = en ? 'Open source. Bring your database back to the minute before the mistake. Verified backups, PITR from the native log, automatically tested restores and recovery into a new database for PostgreSQL, MySQL, MariaDB, MongoDB and Apache Cassandra, on infrastructure you control. Cloud databases get logical backups too.' : 'Open source. Volte seu banco ao minuto antes do erro. Backup verificado, PITR pelo log nativo, restore testado automaticamente e recuperação em banco novo para PostgreSQL, MySQL, MariaDB, MongoDB e Apache Cassandra, na sua infraestrutura. Bancos em nuvem também têm backup lógico.';
    const pages: Record<string, [string, string]> = {
      '/': [en ? 'Verifiable backup and PITR for PostgreSQL, MySQL, MariaDB, MongoDB and Cassandra' : 'Backup e PITR verificáveis para PostgreSQL, MySQL, MariaDB, MongoDB e Cassandra', homeDescription],
      '/primeiros-passos': [en ? 'Getting started' : 'Primeiros passos', en ? 'Install DunckOps on your VPS, online or offline, and create the first owner at /setup.' : 'Instale o DunckOps na sua VPS, com ou sem internet, e crie o primeiro Owner em /setup.'],
      '/terms': [en ? 'Terms of Use' : 'Termos de Uso', en ? 'DunckOps is free software under the Apache-2.0 license.' : 'O DunckOps é software livre sob a licença Apache-2.0.'],
      '/privacy': [en ? 'Privacy Policy' : 'Política de Privacidade', en ? 'This site collects no personal data. DunckOps runs entirely on your infrastructure.' : 'Este site não coleta dados pessoais. O DunckOps roda inteiramente na sua infraestrutura.'],
    };
    const normalized = path === '/termos' ? '/terms' : path === '/privacidade' ? '/privacy' : path;
    const page = pages[normalized];
    const indexable = ['/', '/primeiros-passos', '/terms', '/privacy'].includes(normalized);
    const privateTitle = en ? 'Page not found' : 'Página não encontrada';
    const [title, description] = page || [privateTitle, homeDescription];
    document.title = `DunckOps | ${title}`;
    document.documentElement.lang = language;
    const origin = 'https://get.dunckops.com';
    const canonicalPath = (locale: 'en' | 'pt-BR') => localizedHref(normalized === '/terms' && locale === 'pt-BR' ? '/termos' : normalized === '/privacy' && locale === 'pt-BR' ? '/privacidade' : normalized, locale);
    const canonical = origin + canonicalPath(language);
    function meta(name: string, content: string, property = false) {
      const attribute = property ? 'property' : 'name';
      let element = document.head.querySelector<HTMLMetaElement>(`meta[${attribute}="${name}"]`);
      if (!element) { element = document.createElement('meta'); element.setAttribute(attribute, name); document.head.appendChild(element); }
      element.content = content;
    }
    function link(rel: string, href: string, hreflang?: string) {
      let element = document.head.querySelector<HTMLLinkElement>(`link[rel="${rel}"]${hreflang ? `[hreflang="${hreflang}"]` : ''}`);
      if (!element) { element = document.createElement('link'); element.rel = rel; if (hreflang) element.hreflang = hreflang; document.head.appendChild(element); }
      element.href = href;
    }
    meta('description', description);
    meta('robots', indexable ? 'index, follow' : 'noindex, nofollow');
    meta('og:title', document.title, true);
    meta('og:description', description, true);
    meta('og:url', canonical, true);
    meta('og:locale', en ? 'en_US' : 'pt_BR', true);
    meta('og:locale:alternate', en ? 'pt_BR' : 'en_US', true);
    const image = `${origin}/og-${en ? 'en' : 'pt-br'}.${import.meta.env.PROD ? 'png' : 'svg'}`;
    meta('og:image', image, true);
    meta('twitter:title', document.title);
    meta('twitter:description', description);
    meta('twitter:image', image);
    link('canonical', canonical);
    link('alternate', origin + canonicalPath('en'), 'en');
    link('alternate', origin + canonicalPath('pt-BR'), 'pt-BR');
    link('alternate', origin + canonicalPath('en'), 'x-default');
    document.head.querySelectorAll('script[type="application/ld+json"]').forEach(element => element.remove());
    if (indexable) {
      const schema = document.createElement('script');
      schema.type = 'application/ld+json';
      schema.textContent = JSON.stringify({ '@context': 'https://schema.org', '@type': normalized === '/' ? 'SoftwareApplication' : 'WebPage', name: document.title, description, url: canonical, inLanguage: language, ...(normalized === '/' ? { applicationCategory: 'DeveloperApplication', operatingSystem: 'Linux' } : {}) });
      document.head.appendChild(schema);
    }
    document.documentElement.dataset.seoReady = 'true';
  }, []);
  return null;
}
