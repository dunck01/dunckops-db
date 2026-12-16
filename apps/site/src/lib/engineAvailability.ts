// Public product surface only. Historical contracts/tokens are not rewritten.
export const advertisedEngines = ['postgresql', 'mysql', 'mariadb', 'mongodb', 'cassandra'] as const;
export function isAdvertisedEngine(engine: string): boolean {
  return (advertisedEngines as readonly string[]).includes(engine === 'postgres' ? 'postgresql' : engine);
}
