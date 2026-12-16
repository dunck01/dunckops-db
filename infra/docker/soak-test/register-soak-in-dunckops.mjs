// Script para registrar as 6 engines do Soak Test na plataforma DunckOps
const BASE_URL = 'http://dunckops-api:8080';
const EMAIL = process.env.AUDIT_EMAIL;
const PASSWORD = process.env.AUDIT_PASSWORD;
const PROJECT_ID = 'ba8288c3-fd47-46b5-9e28-882a07c82f0c';
const STORAGE_ID = '1f972dea-d92c-4f0c-bfa0-b699116fb3cc';

async function run() {
  if (!EMAIL || !PASSWORD) throw new Error('AUDIT_EMAIL e AUDIT_PASSWORD devem vir do ambiente.');
  console.log('1. Autenticando com ' + EMAIL + '...');
  const loginRes = await fetch(`${BASE_URL}/api/v1/auth/login`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ email: EMAIL, password: PASSWORD })
  });

  if (!loginRes.ok) {
    throw new Error(`Falha no login: ${loginRes.status} ${await loginRes.text()}`);
  }

  const cookies = loginRes.headers.getSetCookie ? loginRes.headers.getSetCookie() : [loginRes.headers.get('set-cookie')];
  const cookieHeader = cookies.map(c => c.split(';')[0]).join('; ');
  console.log('Autenticado com sucesso!');

  console.log('2. Obtendo CSRF Token...');
  const csrfRes = await fetch(`${BASE_URL}/api/v1/auth/csrf-token`, {
    headers: { 'Cookie': cookieHeader }
  });
  const { csrfToken } = await csrfRes.json();
  const csrfCookies = csrfRes.headers.getSetCookie ? csrfRes.headers.getSetCookie() : [csrfRes.headers.get('set-cookie')];
  const combinedCookies = [...cookies, ...(csrfCookies || [])].filter(Boolean).map(c => c.split(';')[0]).join('; ');
  console.log('CSRF Token obtido com sucesso!');

  const databases = [
    {
      name: 'Soak PostgreSQL 17',
      provider: 'external',
      engine: 'postgres',
      storageConfigId: STORAGE_ID,
      connectionString: process.env.SOAK_POSTGRESQL_CONNECTION_STRING,
      isProvision: false
    },
    {
      name: 'Soak MySQL 8.0',
      provider: 'external',
      engine: 'mysql',
      storageConfigId: STORAGE_ID,
      connectionString: process.env.SOAK_MYSQL_CONNECTION_STRING,
      isProvision: false
    },
    {
      name: 'Soak MariaDB 10.11',
      provider: 'external',
      engine: 'mariadb',
      storageConfigId: STORAGE_ID,
      connectionString: process.env.SOAK_MARIADB_CONNECTION_STRING,
      isProvision: false
    },
    {
      name: 'Soak MongoDB 8.0',
      provider: 'docker',
      engine: 'mongodb',
      storageConfigId: STORAGE_ID,
      connectionString: process.env.SOAK_MONGODB_CONNECTION_STRING,
      isProvision: false
    }
  ];

  const missing = databases.filter(db => !db.connectionString).map(db => `SOAK_${db.engine.toUpperCase()}_CONNECTION_STRING`);
  if (missing.length) throw new Error(`Variaveis de conexao ausentes: ${missing.join(', ')}`);

  console.log('\n3. Cadastrando as 6 engines no projeto first...');
  const registeredIds = [];
  for (const db of databases) {
    process.stdout.write(`  Cadastrando ${db.name}... `);
    const res = await fetch(`${BASE_URL}/api/v1/projects/${PROJECT_ID}/databases`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        'Cookie': combinedCookies,
        'X-CSRF-Token': csrfToken
      },
      body: JSON.stringify(db)
    });

    if (res.ok || res.status === 201) {
      const data = await res.json();
      const id = data.databaseInstance?.id || data.id;
      registeredIds.push({ id, name: db.name, engine: db.engine });
      console.log(`SUCESSO! (ID: ${id})`);
    } else {
      const err = await res.text();
      console.log(`RESPOSTA [${res.status}]: ${err}`);
    }
  }

  console.log('\n4. Testando conectividade direta de cada banco via API...');
  for (const item of registeredIds) {
    process.stdout.write(`  Testando conexão: ${item.name}... `);
    try {
      const testRes = await fetch(`${BASE_URL}/api/v1/databases/${item.id}/test`, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          'Cookie': combinedCookies,
          'X-CSRF-Token': csrfToken
        },
        body: JSON.stringify({})
      });
      const testData = await testRes.json();
      if (testData.success) {
        console.log(`✓ CONECTADO COM SUCESSO!`);
      } else {
        console.log(`✗ FALHA: ${testData.error || JSON.stringify(testData)}`);
      }
    } catch (e) {
      console.log(`ERRO: ${e.message}`);
    }
  }

  console.log('\n===============================================================');
  console.log('>>> CADASTRO CONCLUÍDO! VERIFICANDO LISTAGEM FINAL...       <<<');
  console.log('===============================================================');

  const listRes = await fetch(`${BASE_URL}/api/v1/databases`, {
    headers: { 'Cookie': cookieHeader }
  });
  const listData = await listRes.json();
  console.log(`Total de Bancos Cadastrados no DunckOps: ${listData.totalCount}`);
  for (const item of listData.items || []) {
    console.log(`  - [${item.engine?.toUpperCase()}] ${item.name} (Status: ${item.status || 'Active'})`);
  }
}

run().catch(console.error);
