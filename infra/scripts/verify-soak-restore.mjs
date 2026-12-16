import fs from 'node:fs';
import readline from 'node:readline';
import pg from 'pg';
import mysql from 'mysql2/promise';
import { MongoClient } from 'mongodb';

/**
 * Script de Verificação Cirúrgica de Restore / PITR
 * Uso: node verify-soak-restore.mjs --engine postgresql --target-host localhost --target-port 15433 --cutoff-time "2026-10-14T12:00:00.000Z" --log-file "/var/log/dunckops/soak-populator.jsonl"
 */

const args = process.argv.slice(2);
function getArg(name, defaultValue = null) {
  const idx = args.indexOf(`--${name}`);
  return idx !== -1 && args[idx + 1] ? args[idx + 1] : defaultValue;
}

const engine = getArg('engine');
const targetHost = getArg('target-host', 'localhost');
const targetPort = parseInt(getArg('target-port', '0'), 10);
const cutoffTimeStr = getArg('cutoff-time');
const logFile = getArg('log-file', 'soak-populator.jsonl');

if (!engine || !cutoffTimeStr) {
  console.log(`
Uso do Verificador Forense de PITR / Restore:
  node verify-soak-restore.mjs --engine <engine> --cutoff-time "<ISO_UTC_TIME>" [opções]

Parâmetros:
  --engine       : postgresql | mysql | mariadb | mongodb
  --cutoff-time  : Ponto no tempo UTC exato do corte (ex: "2026-10-14T14:30:00.000Z")
  --log-file     : Caminho do arquivo JSONL gerado pelo soak-populator
  --target-host  : Host do banco restaurado (padrão: localhost)
  --target-port  : Porta do banco restaurado
  `);
  process.exit(1);
}

const cutoffDate = new Date(cutoffTimeStr);
if (isNaN(cutoffDate.getTime())) {
  console.error(`ERRO: Cutoff time inválido: ${cutoffTimeStr}`);
  process.exit(1);
}

console.log('==================================================================');
console.log('>>> VERIFICAÇÃO FORENSE DE RESTORE & INTEGRIDADE DE PITR       <<<');
console.log(`>>> Engine: ${engine.toUpperCase()}`);
console.log(`>>> Ponto de Corte (Target UTC): ${cutoffTimeStr}`);
console.log(`>>> Arquivo de Auditoria: ${logFile}`);
console.log('==================================================================\n');

async function parseAuditLog() {
  if (!fs.existsSync(logFile)) {
    throw new Error(`Arquivo de log de auditoria não encontrado: ${logFile}`);
  }

  const fileStream = fs.createReadStream(logFile);
  const rl = readline.createInterface({ input: fileStream, crlfDelay: Infinity });

  let beforeRecord = null;
  let afterRecord = null;
  let totalBeforeCount = 0;

  for await (const line of rl) {
    if (!line.trim()) continue;
    try {
      const entry = JSON.parse(line);
      if (entry.engine !== engine || entry.status !== 'OK') continue;

      const entryDate = new Date(entry.timestamp);

      if (entryDate <= cutoffDate) {
        beforeRecord = entry;
        totalBeforeCount++;
      } else if (!afterRecord && entryDate > cutoffDate) {
        afterRecord = entry;
      }
    } catch (e) {}
  }

  return { beforeRecord, afterRecord, totalBeforeCount };
}

async function verifyTargetDatabase(beforeRecord, afterRecord, expectedCount) {
  console.log('\n[ANÁLISE DE LOG FORENSE]');
  console.log(`- Total de transações antes do corte: ${expectedCount}`);
  if (beforeRecord) {
    console.log(`- Última transação esperada (BEFORE): [Iteração #${beforeRecord.iteration}] às ${beforeRecord.timestamp} (UUID: ${beforeRecord.event_uuid})`);
  } else {
    console.warn('- Nenhuma transação anterior ao corte encontrada no log.');
  }

  if (afterRecord) {
    console.log(`- Primeira transação excluída (AFTER): [Iteração #${afterRecord.iteration}] às ${afterRecord.timestamp} (UUID: ${afterRecord.event_uuid})`);
  }

  console.log('\n[CONECTANDO AO BANCO RESTAURADO]');
  let restoredCount = 0;
  let hasBeforeRecord = false;
  let hasAfterRecord = false;

  // Verificações específicas por engine no banco restaurado
  if (engine === 'postgresql') {
    const client = new pg.Client({
      host: targetHost,
      port: targetPort || 15432,
      user: process.env.POSTGRES_USER || 'soak_user',
      password: process.env.SOAK_POSTGRESQL_PASSWORD || process.env.POSTGRES_PASSWORD,
      database: process.env.POSTGRES_DB || 'soak_postgres',
    });
    await client.connect();
    const countRes = await client.query('SELECT COUNT(*) AS total FROM soak_events');
    restoredCount = parseInt(countRes.rows[0].total, 10);

    if (beforeRecord) {
      const bRes = await client.query('SELECT * FROM soak_events WHERE event_uuid = $1', [beforeRecord.event_uuid]);
      hasBeforeRecord = bRes.rows.length === 1 && bRes.rows[0].checksum_sha256 === beforeRecord.checksum_sha256;
    }
    if (afterRecord) {
      const aRes = await client.query('SELECT * FROM soak_events WHERE event_uuid = $1', [afterRecord.event_uuid]);
      hasAfterRecord = aRes.rows.length > 0;
    }
    await client.end();

  } else if (engine === 'mysql' || engine === 'mariadb') {
    const conn = await mysql.createConnection({
      host: targetHost,
      port: targetPort || (engine === 'mysql' ? 13306 : 13307),
      user: 'soak_user',
      password: (engine === 'mysql' ? process.env.SOAK_MYSQL_PASSWORD : process.env.SOAK_MARIADB_PASSWORD),
      database: engine === 'mysql' ? 'soak_mysql' : 'soak_mariadb',
    });
    const [cRows] = await conn.query('SELECT COUNT(*) AS total FROM soak_events');
    restoredCount = Number(cRows[0].total);

    if (beforeRecord) {
      const [bRows] = await conn.query('SELECT * FROM soak_events WHERE event_uuid = ?', [beforeRecord.event_uuid]);
      hasBeforeRecord = bRows.length === 1 && bRows[0].checksum_sha256 === beforeRecord.checksum_sha256;
    }
    if (afterRecord) {
      const [aRows] = await conn.query('SELECT * FROM soak_events WHERE event_uuid = ?', [afterRecord.event_uuid]);
      hasAfterRecord = aRows.length > 0;
    }
    await conn.end();

  } else if (engine === 'mongodb') {
    const mClient = new MongoClient(`mongodb://${targetHost}:${targetPort || 27017}/soak_mongo?directConnection=true`);
    await mClient.connect();
    const col = mClient.db().collection('soak_events');
    restoredCount = await col.countDocuments();

    if (beforeRecord) {
      const bDoc = await col.findOne({ event_uuid: beforeRecord.event_uuid });
      hasBeforeRecord = bDoc !== null && bDoc.checksum_sha256 === beforeRecord.checksum_sha256;
    }
    if (afterRecord) {
      const aDoc = await col.findOne({ event_uuid: afterRecord.event_uuid });
      hasAfterRecord = aDoc !== null;
    }
    await mClient.close();
  }

  console.log('\n==================================================================');
  console.log('>>> RELATÓRIO DE AUDITORIA FORENSE DE RESTORE / PITR           <<<');
  console.log('==================================================================');
  console.log(`Contagem de linhas no banco restaurado : ${restoredCount}`);
  console.log(`Contagem esperada no ponto de corte     : ${expectedCount}`);
  console.log(`Último registro antes do corte presente : ${hasBeforeRecord ? 'SIM (100% ÍNTEGRO, HASH CONFERE)' : 'FALHA (AUSENTE OU DIVERGENTE)'}`);
  console.log(`Registro posterior ao corte ausente     : ${!hasAfterRecord ? 'SIM (CORTE EXATO RESPEITADO)' : 'FALHA (VAZAMENTO PÓS-CORTE)'}`);

  const passed = restoredCount === expectedCount && hasBeforeRecord && !hasAfterRecord;

  if (passed) {
    console.log('\n==================================================================');
    console.log(`✓ SUCESSO ABSOLUTO: O RESTORE PITR DE ${engine.toUpperCase()} FOI VALIDADO COM SUCESSO!`);
    console.log('  Nenhuma perda de dados antes do corte e nenhum vazamento posterior.');
    console.log('==================================================================\n');
  } else {
    console.error('\n==================================================================');
    console.error(`✗ FALHA NA VALIDAÇÃO FORENSE: Desvio detectado no restore de ${engine.toUpperCase()}!`);
    console.error('==================================================================\n');
    process.exit(1);
  }
}

async function run() {
  const { beforeRecord, afterRecord, totalBeforeCount } = await parseAuditLog();
  await verifyTargetDatabase(beforeRecord, afterRecord, totalBeforeCount);
}

run().catch((err) => {
  console.error('ERRO FATAL NA VERIFICAÇÃO:', err);
  process.exit(1);
});
