const BASE_URL = 'http://dunckops-api:8080';
const EMAIL = process.env.AUDIT_EMAIL;
const PASSWORD = process.env.AUDIT_PASSWORD;

async function testAll() {
  const loginRes = await fetch(`${BASE_URL}/api/v1/auth/login`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ email: EMAIL, password: PASSWORD })
  });
  const cookies = loginRes.headers.getSetCookie ? loginRes.headers.getSetCookie() : [loginRes.headers.get('set-cookie')];
  const cookieHeader = cookies.map(c => c.split(';')[0]).join('; ');

  const csrfRes = await fetch(`${BASE_URL}/api/v1/auth/csrf-token`, {
    headers: { 'Cookie': cookieHeader }
  });
  const { csrfToken } = await csrfRes.json();
  const csrfCookies = csrfRes.headers.getSetCookie ? csrfRes.headers.getSetCookie() : [csrfRes.headers.get('set-cookie')];
  const combinedCookies = [...cookies, ...(csrfCookies || [])].filter(Boolean).map(c => c.split(';')[0]).join('; ');

  const listRes = await fetch(`${BASE_URL}/api/v1/databases?pageSize=20`, {
    headers: { 'Cookie': combinedCookies }
  });
  const list = await listRes.json();

  console.log(`\nTestando conexão de cada banco cadastrado...`);
  // Agrupa pelos 6 nomes únicos
  const seen = new Set();
  for (const db of list.items || []) {
    if (seen.has(db.name)) continue;
    seen.add(db.name);
    process.stdout.write(`  Testando [${db.engine?.toUpperCase()}] ${db.name}... `);
    try {
      const testRes = await fetch(`${BASE_URL}/api/v1/databases/${db.id}/test`, {
        method: 'POST',
        headers: {
          'Cookie': combinedCookies,
          'X-CSRF-Token': csrfToken
        }
      });
      const resJson = await testRes.json();
      console.log(resJson.success ? 'CONECTADO COM SUCESSO! ✓' : `RESPOSTA: ${JSON.stringify(resJson)}`);
    } catch (e) {
      console.log(`ERRO: ${e.message}`);
    }
  }
}

testAll().catch(console.error);
