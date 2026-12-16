export function requiredEnv(name) {
  const value = process.env[name];
  if (!value) throw new Error(`Defina ${name}; credenciais nao possuem fallback.`);
  return value;
}

export function requiredJsonEnv(name) {
  const value = requiredEnv(name);
  try {
    const parsed = JSON.parse(value);
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) throw new Error();
    return parsed;
  } catch {
    throw new Error(`JSON de ${name} invalido; valor omitido.`);
  }
}
