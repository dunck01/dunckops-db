import { getLanguage, type Language } from './i18n';

// Public project links. The repository is the single place for code, docs and support.
export const repoUrl = 'https://github.com/dunck01/dunckops-db';
export const docsUrl = `${repoUrl}/tree/main/Docs`;
export const issuesUrl = `${repoUrl}/issues`;
export const discussionsUrl = `${repoUrl}/discussions`;
export const licenseUrl = `${repoUrl}/blob/main/LICENSE`;
export const securityUrl = `${repoUrl}/security/policy`;
// The installer elevates itself with sudo when needed. The Portuguese pages ask for Portuguese messages explicitly:
// most VPS images run an English locale. `env` adds variables such as WEB_PORT=8080.
export function installCommand(language: Language = getLanguage(), env = ''): string {
  const vars = [language === 'pt-BR' ? 'DUNCKOPS_LANG=pt-BR' : '', env].filter(Boolean).join(' ');
  return `curl -fsSL https://get.dunckops.com/install.sh | ${vars ? vars + ' ' : ''}bash`;
}
export const offlineBundleUrl = `${repoUrl}/releases/latest`;
export const contributingUrl = `${repoUrl}/blob/main/CONTRIBUTING.md`;

// Optional donations. Empty values keep the "Apoie o projeto" block hidden on the site.
// sponsorUrl: GitHub Sponsors profile (e.g. https://github.com/sponsors/<user>), only after approval.
// pixKey: a random Pix key (never CPF, email or phone: the site is public).
export const sponsorUrl = 'https://github.com/sponsors/dunck01';
export const pixKey = '';
