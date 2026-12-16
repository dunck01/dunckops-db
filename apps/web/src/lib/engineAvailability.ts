// Product surface policy, independent from backend capability detection.
// Do not delete resources from here.
export const availableEngines = ['postgresql', 'mysql', 'mariadb', 'mongodb', 'cassandra'] as const;

// Dormant engines the server explicitly opted in (GET /system/engine-surface). The server
// still enforces the opt-in on every request; this only reveals the matching UI.
let experimentalEngines: readonly string[] = [];

export function setExperimentalEngines(engines: readonly string[]) {
  // No engine is currently experimental; the hook stays for future opt-in engines.
  experimentalEngines = engines.filter(engine => !(availableEngines as readonly string[]).includes(engine));
}

export function normalizeAvailableEngine(engine: unknown): string {
  if (typeof engine === 'number') return ['postgresql', 'mongodb', 'mysql', 'mariadb', 'redis', 'cassandra'][engine] ?? '';
  const value = String(engine ?? '').trim().toLowerCase().replace(/[ _-]/g, '');
  return ({ postgres: 'postgresql', postgresql: 'postgresql', mysql: 'mysql', mariadb: 'mariadb', mongo: 'mongodb', mongodb: 'mongodb', cassandra: 'cassandra', apachecassandra: 'cassandra' } as Record<string, string>)[value] ?? value;
}

export function isExperimentalEngine(engine: unknown): boolean {
  return experimentalEngines.includes(normalizeAvailableEngine(engine));
}

export function isEngineAvailable(engine: unknown): boolean {
  return (availableEngines as readonly string[]).includes(normalizeAvailableEngine(engine)) || isExperimentalEngine(engine);
}
