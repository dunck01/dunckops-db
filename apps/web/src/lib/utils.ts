import { clsx, type ClassValue } from 'clsx';
import { twMerge } from 'tailwind-merge';
import { locale } from './i18n';

export function cn(...inputs: ClassValue[]) {
  return twMerge(clsx(inputs));
}

export function formatDate(date: string | Date | null): string {
  if (!date) return '-';
  return new Date(date).toLocaleString(locale);
}

export function formatNumber(value: number, digits = 0): string {
  return value.toLocaleString(locale, { minimumFractionDigits: digits, maximumFractionDigits: digits });
}

export function formatBytes(value: string | number | bigint | null | undefined): string {
  if (value === null || value === undefined) return '-';
  const bytes = Number(value);
  if (!Number.isFinite(bytes) || bytes < 0) return '-';
  if (bytes === 0) return '0 B';

  const units = ['B', 'KB', 'MB', 'GB', 'TB', 'PB'];
  const index = Math.min(Math.floor(Math.log(bytes) / Math.log(1024)), units.length - 1);
  const amount = bytes / Math.pow(1024, index);
  return `${amount.toLocaleString(locale, { minimumFractionDigits: amount >= 10 ? 0 : 1, maximumFractionDigits: amount >= 10 ? 0 : 1 })} ${units[index]}`;
}

export function maskConnectionString(cs: string): string {
  if (!cs) return '';
  try {
    const url = new URL(cs);
    if (url.password) {
      url.password = '***';
    }
    return url.toString();
  } catch {
    return cs.slice(0, 20) + '...';
  }
}

export async function copyToClipboard(text: string): Promise<boolean> {
  if (!text) return false;
  
  if (navigator.clipboard && window.isSecureContext) {
    try {
      await navigator.clipboard.writeText(text);
      return true;
    } catch (err) {
      console.warn('Clipboard API failed, using fallback', err);
    }
  }

  // Fallback
  try {
    const textArea = document.createElement('textarea');
    textArea.value = text;
    // Prevent scrolling
    textArea.style.top = '0';
    textArea.style.left = '0';
    textArea.style.position = 'fixed';
    document.body.appendChild(textArea);
    textArea.focus();
    textArea.select();
    
    const successful = document.execCommand('copy');
    document.body.removeChild(textArea);
    return successful;
  } catch (err) {
    console.error('Fallback copy to clipboard failed', err);
    return false;
  }
}

export function isLocalOrInternalHost(host?: string | null): boolean {
  if (!host) return false;
  const h = host.toLowerCase().trim();
  if (h === 'localhost' || h === '127.0.0.1' || h === '::1' || h === '0.0.0.0' || h === '::' || h === 'host.docker.internal') return true;
  if (!h.includes('.') || h.endsWith('.local') || h.endsWith('.internal')) return true;
  return false;
}

export function normalizeHost(host?: string | null): string {
  if (!host) return '-';
  const cleanHost = host.split('/')[0].split(',')[0].split(':')[0].trim();
  if (typeof window === 'undefined') return cleanHost;
  const pageHost = window.location.hostname;
  if (isLocalOrInternalHost(cleanHost) && pageHost && !isLocalOrInternalHost(pageHost)) {
    return pageHost;
  }
  return cleanHost;
}

// Endpoint shown to people: the published host port when the agent reported one, otherwise the stored endpoint.
export function getDatabaseEndpoint(db: { host?: string | null; port: number; publishedBindAddress?: string | null; publishedPort?: number | null }) {
  if (db.publishedPort && db.publishedBindAddress) {
    const bind = db.publishedBindAddress.trim();
    const allInterfaces = bind === '0.0.0.0' || bind === '::';
    const loopback = bind === '127.0.0.1' || bind === '::1';
    const pageHost = typeof window === 'undefined' ? '' : window.location.hostname;
    const host = allInterfaces ? (pageHost || bind) : bind.includes(':') ? `[${bind}]` : bind;
    return { host, port: db.publishedPort, serverOnly: loopback };
  }
  return { host: normalizeHost(db.host), port: db.port, serverOnly: false };
}

export function normalizeLocalConnectionHost(value: string): string {
  if (typeof window === 'undefined' || !value) return value;
  const pageHost = window.location.hostname;
  if (!pageHost || isLocalOrInternalHost(pageHost)) return value;

  // 1. URL formats (postgresql://..., mongodb://..., mysql://...)
  try {
    const url = new URL(value);
    if (isLocalOrInternalHost(url.hostname)) {
      url.hostname = pageHost;
      return url.toString();
    }
    return value;
  } catch {
    // Continue with regex for non-URL formats
  }

  let result = value;

  // 2. MySQL/MariaDB key-value: Server=host[;Port=port]
  result = result.replace(
    /(Server\s*=\s*)([^,;:\s]+)([,:]\d+)?/i,
    (match, prefix, host, portPart = '') => {
      if (isLocalOrInternalHost(host)) {
        return `${prefix}${pageHost}${portPart}`;
      }
      return match;
    }
  );

  // 4. Cassandra driver: Contact Points=host[,host]
  result = result.replace(
    /(Contact Points\s*=\s*)([^,;:\s]+)/i,
    (match, prefix, host) => (isLocalOrInternalHost(host) ? `${prefix}${pageHost}` : match)
  );

  // 5. Standard Key-Value Host: Host=host
  result = result.replace(
    /(Host\s*=\s*)([^;:\s]+)/i,
    (match, prefix, host) => {
      if (isLocalOrInternalHost(host)) {
        return `${prefix}${pageHost}`;
      }
      return match;
    }
  );

  return result;
}

function normalizeEngine(engine?: string | number | null): string {
  if (typeof engine === 'number') {
    if (engine === 1) return 'mongodb';
    if (engine === 2) return 'mysql';
    if (engine === 3) return 'mariadb';
    if (engine === 5) return 'cassandra';
    return 'postgresql';
  }
  return (engine || 'postgresql').toLowerCase().trim();
}

export function getEngineLogTerm(engine?: string | number | null): string {
  const e = normalizeEngine(engine);
  if (e === 'mysql' || e === 'mariadb') return 'Binlog';
  if (e === 'mongodb') return 'Oplog';
  if (e === 'cassandra') return 'Commitlog';
  return 'WAL';
}

export function getEngineDisplayName(engine?: string | number | null): string {
  const e = normalizeEngine(engine);
  if (e === 'mysql') return 'MySQL';
  if (e === 'mariadb') return 'MariaDB';
  if (e === 'mongodb') return 'MongoDB';
  if (e === 'cassandra') return 'Apache Cassandra';
  return 'PostgreSQL';
}

export function getEngineDefaultUser(engine?: string | number | null): string {
  const e = normalizeEngine(engine);
  if (e === 'mysql' || e === 'mariadb') return 'root';
  if (e === 'mongodb') return 'mongoroot';
  if (e === 'cassandra') return 'dunckops';
  return 'postgres';
}

export function getEngineDefaultDb(engine?: string | number | null): string {
  const e = normalizeEngine(engine);
  if (e === 'mysql' || e === 'mariadb') return 'mysql';
  if (e === 'mongodb') return 'admin';
  // Never a system keyspace: the operator chooses the application keyspace.
  if (e === 'cassandra') return '';
  return 'postgres';
}




// Engines report build suffixes (e.g. "11.4.13-MariaDB-ubu2404-log"): show only the numeric release.
export function formatEngineVersion(version?: string | null): string {
  if (!version) return '';
  return /^\d+(?:\.\d+){0,2}/.exec(version)?.[0] ?? version;
}
