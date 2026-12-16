import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import pg from 'pg';
import mysql from 'mysql2/promise';
import { MongoClient } from 'mongodb';

const intervalSeconds = parseInt(process.env.INTERVAL_SECONDS || '45', 10);
const logFilePath = process.env.LOG_FILE_PATH || '/var/log/dunckops/soak-populator.jsonl';

// Certifica diretório de log
const logDir = path.dirname(logFilePath);
if (!fs.existsSync(logDir)) {
  fs.mkdirSync(logDir, { recursive: true });
}

function appendLog(entry) {
  const line = JSON.stringify(entry) + '\n';
  fs.appendFileSync(logFilePath, line, 'utf8');
}

console.log('===============================================================');
console.log('>>> INICIANDO DUNCKOPS MULTI-ENGINE SOAK POPULATOR (24H SOAK) <<<');
console.log(`>>> Intervalo de Ciclo: ${intervalSeconds} segundos               <<<`);
console.log(`>>> Arquivo de Auditoria Forense: ${logFilePath} <<<`);
console.log('===============================================================');

// ==========================================
// 1. ADAPTER POSTGRESQL
// ==========================================
const pgPool = new pg.Pool({
  host: process.env.POSTGRES_HOST || 'soak-postgres',
  port: parseInt(process.env.POSTGRES_PORT || '5432', 10),
  user: process.env.POSTGRES_USER || 'soak_user',
  password: process.env.POSTGRES_PASSWORD || 'SoakPass@2026',
  database: process.env.POSTGRES_DB || 'soak_postgres',
  max: 3,
  connectionTimeoutMillis: 10000,
});

async function initPostgres() {
  await pgPool.query(`
    CREATE TABLE IF NOT EXISTS soak_events (
      id BIGSERIAL PRIMARY KEY,
      event_uuid VARCHAR(36) NOT NULL,
      iteration INT NOT NULL,
      inserted_at TIMESTAMP WITH TIME ZONE DEFAULT NOW(),
      engine VARCHAR(32) NOT NULL,
      payload TEXT NOT NULL,
      checksum_sha256 VARCHAR(64) NOT NULL
    );
    CREATE INDEX IF NOT EXISTS idx_soak_pg_time ON soak_events (inserted_at);
  `);
}

async function insertPostgres(iteration, eventUuid, isoTime, payload, checksum) {
  const t0 = Date.now();
  await pgPool.query(
    `INSERT INTO soak_events (event_uuid, iteration, inserted_at, engine, payload, checksum_sha256)
     VALUES ($1, $2, $3, 'postgresql', $4, $5)`,
    [eventUuid, iteration, isoTime, payload, checksum]
  );
  const countRes = await pgPool.query('SELECT COUNT(*) AS total FROM soak_events');
  return { count: parseInt(countRes.rows[0].total, 10), latencyMs: Date.now() - t0 };
}

// ==========================================
// 2. ADAPTER MYSQL
// ==========================================
const mysqlPool = mysql.createPool({
  host: process.env.MYSQL_HOST || 'soak-mysql',
  port: parseInt(process.env.MYSQL_PORT || '3306', 10),
  user: process.env.MYSQL_USER || 'soak_user',
  password: process.env.MYSQL_PASSWORD || 'SoakPass@2026',
  database: process.env.MYSQL_DB || 'soak_mysql',
  waitForConnections: true,
  connectionLimit: 3,
});

async function initMysql() {
  await mysqlPool.query(`
    CREATE TABLE IF NOT EXISTS soak_events (
      id BIGINT AUTO_INCREMENT PRIMARY KEY,
      event_uuid VARCHAR(36) NOT NULL,
      iteration INT NOT NULL,
      inserted_at DATETIME(6) DEFAULT CURRENT_TIMESTAMP(6),
      engine VARCHAR(32) NOT NULL,
      payload TEXT NOT NULL,
      checksum_sha256 VARCHAR(64) NOT NULL,
      INDEX idx_soak_mysql_time (inserted_at)
    ) ENGINE=InnoDB;
  `);
}

async function insertMysql(iteration, eventUuid, isoTime, payload, checksum) {
  const t0 = Date.now();
  await mysqlPool.query(
    `INSERT INTO soak_events (event_uuid, iteration, inserted_at, engine, payload, checksum_sha256)
     VALUES (?, ?, ?, 'mysql', ?, ?)`,
    [eventUuid, iteration, isoTime.replace('T', ' ').replace('Z', ''), payload, checksum]
  );
  const [rows] = await mysqlPool.query('SELECT COUNT(*) AS total FROM soak_events');
  return { count: Number(rows[0].total), latencyMs: Date.now() - t0 };
}

// ==========================================
// 3. ADAPTER MARIADB
// ==========================================
const mariadbPool = mysql.createPool({
  host: process.env.MARIADB_HOST || 'soak-mariadb',
  port: parseInt(process.env.MARIADB_PORT || '3306', 10),
  user: process.env.MARIADB_USER || 'soak_user',
  password: process.env.MARIADB_PASSWORD || 'SoakPass@2026',
  database: process.env.MARIADB_DB || 'soak_mariadb',
  waitForConnections: true,
  connectionLimit: 3,
});

async function initMariadb() {
  await mariadbPool.query(`
    CREATE TABLE IF NOT EXISTS soak_events (
      id BIGINT AUTO_INCREMENT PRIMARY KEY,
      event_uuid VARCHAR(36) NOT NULL,
      iteration INT NOT NULL,
      inserted_at DATETIME(6) DEFAULT CURRENT_TIMESTAMP(6),
      engine VARCHAR(32) NOT NULL,
      payload TEXT NOT NULL,
      checksum_sha256 VARCHAR(64) NOT NULL,
      INDEX idx_soak_maria_time (inserted_at)
    ) ENGINE=InnoDB;
  `);
}

async function insertMariadb(iteration, eventUuid, isoTime, payload, checksum) {
  const t0 = Date.now();
  await mariadbPool.query(
    `INSERT INTO soak_events (event_uuid, iteration, inserted_at, engine, payload, checksum_sha256)
     VALUES (?, ?, ?, 'mariadb', ?, ?)`,
    [eventUuid, iteration, isoTime.replace('T', ' ').replace('Z', ''), payload, checksum]
  );
  const [rows] = await mariadbPool.query('SELECT COUNT(*) AS total FROM soak_events');
  return { count: Number(rows[0].total), latencyMs: Date.now() - t0 };
}

// ==========================================
// 4. ADAPTER MONGODB
// ==========================================
const mongoUri = process.env.MONGO_URI || 'mongodb://soak-mongo:27017/soak_mongo?replicaSet=rs0&directConnection=true';
const mongoClient = new MongoClient(mongoUri, { connectTimeoutMS: 10000, serverSelectionTimeoutMS: 10000 });
let mongoDbInstance = null;

async function initMongo() {
  await mongoClient.connect();
  mongoDbInstance = mongoClient.db();
  const collection = mongoDbInstance.collection('soak_events');
  await collection.createIndex({ inserted_at: 1 });
  await collection.createIndex({ event_uuid: 1 }, { unique: true });
}

async function insertMongo(iteration, eventUuid, isoTime, payload, checksum) {
  const t0 = Date.now();
  const collection = mongoDbInstance.collection('soak_events');
  await collection.insertOne({
    event_uuid: eventUuid,
    iteration,
    inserted_at: new Date(isoTime),
    engine: 'mongodb',
    payload,
    checksum_sha256: checksum,
  });
  const total = await collection.countDocuments();
  return { count: total, latencyMs: Date.now() - t0 };
}

// ==========================================
// INICIALIZAÇÃO RESILIENTE COM RETRY
// ==========================================
const engines = [
  { id: 'postgresql', name: 'PostgreSQL 17', init: initPostgres, insert: insertPostgres },
  { id: 'mysql', name: 'MySQL 8.0', init: initMysql, insert: insertMysql },
  { id: 'mariadb', name: 'MariaDB 10.11', init: initMariadb, insert: insertMariadb },
  { id: 'mongodb', name: 'MongoDB 8.0 (ReplSet)', init: initMongo, insert: insertMongo },
];

async function initializeEngines() {
  console.log('>>> [PREFLIGHT] Inicializando conexões e schemas das 6 engines...');
  for (const eng of engines) {
    let ready = false;
    let attempts = 0;
    while (!ready && attempts < 30) {
      attempts++;
      try {
        process.stdout.write(`  [${eng.name}] Tentativa ${attempts}/30... `);
        await eng.init();
        console.log('PRONTO!');
        ready = true;
      } catch (err) {
        console.log(`Aguardando disponibilidade (${err.message.split('\n')[0]})...`);
        await new Promise((r) => setTimeout(r, 4000));
      }
    }
    if (!ready) {
      console.error(`AVISO CRÍTICO: Não foi possível conectar a ${eng.name} após 30 tentativas. Tentaremos novamente no loop.`);
    }
  }
}

// ==========================================
// LOOP DE EXECUÇÃO A CADA 45 SEGUNDOS
// ==========================================
async function main() {
  await initializeEngines();

  console.log('\n===============================================================');
  console.log('>>> TODAS AS ENGINES INICIALIZADAS. CICLO DE 45s INICIADO!   <<<');
  console.log('===============================================================\n');

  let iteration = 0;

  while (true) {
    iteration++;
    const cycleStart = Date.now();
    const eventUuid = crypto.randomUUID();
    const isoTime = new Date().toISOString();

    console.log(`[CICLO #${iteration}] [${isoTime}] Gerando lote de inserções (45s step)...`);

    for (const eng of engines) {
      const payloadData = JSON.stringify({
        iteration,
        uuid: eventUuid,
        engine: eng.id,
        timestamp: isoTime,
        metric_tx_id: crypto.randomBytes(8).toString('hex'),
        random_value: Math.floor(Math.random() * 100000),
        status: 'COMMITTED',
      });

      const hash = crypto.createHash('sha256');
      hash.update(`${iteration}:${isoTime}:${eng.id}:${payloadData}`);
      const checksum = hash.digest('hex');

      try {
        const result = await eng.insert(iteration, eventUuid, isoTime, payloadData, checksum);
        const logEntry = {
          iteration,
          timestamp: isoTime,
          engine: eng.id,
          event_uuid: eventUuid,
          checksum_sha256: checksum,
          accumulated_rows: result.count,
          latency_ms: result.latencyMs,
          status: 'OK',
        };
        appendLog(logEntry);
        console.log(`  ✓ ${eng.name.padEnd(24)} | Linhas: ${result.count.toString().padStart(6)} | Latência: ${result.latencyMs.toString().padStart(4)}ms | SHA: ${checksum.substring(0, 12)}...`);
      } catch (err) {
        const logEntry = {
          iteration,
          timestamp: isoTime,
          engine: eng.id,
          event_uuid: eventUuid,
          checksum_sha256: checksum,
          error: err.message,
          status: 'ERROR',
        };
        appendLog(logEntry);
        console.error(`  ✗ ${eng.name.padEnd(24)} | FALHA: ${err.message}`);
      }
    }

    const elapsed = Date.now() - cycleStart;
    const sleepMs = Math.max(0, intervalSeconds * 1000 - elapsed);
    console.log(`[CICLO #${iteration} CONCLUÍDO] Duração da rodada: ${elapsed}ms. Aguardando ${Math.round(sleepMs / 1000)}s até o próximo ciclo...\n`);
    await new Promise((r) => setTimeout(r, sleepMs));
  }
}

main().catch((err) => {
  console.error('ERRO FATAL NO POPULATOR:', err);
  process.exit(1);
});
