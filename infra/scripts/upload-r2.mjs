#!/usr/bin/env node

import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import https from 'node:https';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const root = path.resolve(__dirname, '..', '..');

// Load .env if present and env vars are not set
function loadEnvFile() {
  const envPath = path.join(root, '.env');
  if (fs.existsSync(envPath)) {
    const lines = fs.readFileSync(envPath, 'utf8').split(/\r?\n/);
    for (const line of lines) {
      const trimmed = line.trim();
      if (!trimmed || trimmed.startsWith('#')) continue;
      const eqIdx = trimmed.indexOf('=');
      if (eqIdx > 0) {
        const key = trimmed.slice(0, eqIdx).trim();
        const val = trimmed.slice(eqIdx + 1).trim().replace(/^["']|["']$/g, '');
        if (!process.env[key]) {
          process.env[key] = val;
        }
      }
    }
  }
}

loadEnvFile();

const accessKeyId = process.env.R2_ACCESS_KEY_ID;
const secretAccessKey = process.env.R2_SECRET_ACCESS_KEY;
const endpoint = process.env.R2_ENDPOINT;
const bucket = process.env.R2_BUCKET || 'dunckops';

if (!accessKeyId || !secretAccessKey || !endpoint) {
  console.error('Erro: R2_ACCESS_KEY_ID, R2_SECRET_ACCESS_KEY e R2_ENDPOINT devem estar definidos.');
  process.exit(1);
}

// Parse CLI args
const args = process.argv.slice(2);
let filePath = '';
let targetKey = '';
let maxReleases = 5;

for (let i = 0; i < args.length; i++) {
  if (args[i] === '--file' && args[i + 1]) {
    filePath = args[++i];
  } else if (args[i] === '--key' && args[i + 1]) {
    targetKey = args[++i];
  } else if (args[i] === '--max-releases' && args[i + 1]) {
    maxReleases = parseInt(args[++i], 10) || 5;
  }
}

if (!filePath) {
  console.error('Uso: node infra/scripts/upload-r2.mjs --file <caminho_arquivo> [--key <chave_s3>] [--max-releases <numero>]');
  process.exit(1);
}

const resolvedPath = path.isAbsolute(filePath) ? filePath : path.resolve(root, filePath);
if (!fs.existsSync(resolvedPath)) {
  console.error(`Arquivo nao encontrado: ${resolvedPath}`);
  process.exit(1);
}

const fileName = path.basename(resolvedPath);
if (!targetKey) {
  targetKey = `releases/${fileName}`;
}

function getSignatureKey(key, dateStamp, regionName, serviceName) {
  const kDate = crypto.createHmac('sha256', 'AWS4' + key).update(dateStamp).digest();
  const kRegion = crypto.createHmac('sha256', kDate).update(regionName).digest();
  const kService = crypto.createHmac('sha256', kRegion).update(serviceName).digest();
  const kSigning = crypto.createHmac('sha256', kService).update('aws4_request').digest();
  return kSigning;
}

async function uploadFile(srcPath, destKey, contentType = 'application/octet-stream') {
  const stat = fs.statSync(srcPath);
  const totalBytes = stat.size;
  const sizeMB = (totalBytes / (1024 * 1024)).toFixed(2);
  console.log(`\nIniciando upload para Cloudflare R2:`);
  console.log(`  Arquivo: ${path.basename(srcPath)} (${sizeMB} MB)`);
  console.log(`  Bucket:  ${bucket}`);
  console.log(`  Chave:   ${destKey}`);

  const now = new Date();
  const amzDate = now.toISOString().replace(/[:-]|\.\d{3}/g, '');
  const dateStamp = amzDate.substring(0, 8);
  const region = 'auto';
  const service = 's3';

  const encodedKey = destKey.split('/').map(encodeURIComponent).join('/');
  const canonicalUri = `/${bucket}/${encodedKey}`;
  const url = new URL(`${endpoint}${canonicalUri}`);
  const payloadHash = 'UNSIGNED-PAYLOAD';

  const canonicalHeaders = `host:${url.host}\nx-amz-content-sha256:${payloadHash}\nx-amz-date:${amzDate}\n`;
  const signedHeaders = 'host;x-amz-content-sha256;x-amz-date';

  const canonicalRequest = [
    'PUT',
    canonicalUri,
    '',
    canonicalHeaders,
    signedHeaders,
    payloadHash
  ].join('\n');

  const credentialScope = `${dateStamp}/${region}/${service}/aws4_request`;
  const stringToSign = [
    'AWS4-HMAC-SHA256',
    amzDate,
    credentialScope,
    crypto.createHash('sha256').update(canonicalRequest).digest('hex')
  ].join('\n');

  const signingKey = getSignatureKey(secretAccessKey, dateStamp, region, service);
  const signature = crypto.createHmac('sha256', signingKey).update(stringToSign).digest('hex');
  const authHeader = `AWS4-HMAC-SHA256 Credential=${accessKeyId}/${credentialScope}, SignedHeaders=${signedHeaders}, Signature=${signature}`;

  const options = {
    method: 'PUT',
    hostname: url.hostname,
    port: 443,
    path: canonicalUri,
    headers: {
      'Host': url.host,
      'x-amz-date': amzDate,
      'x-amz-content-sha256': payloadHash,
      'Authorization': authHeader,
      'Content-Length': totalBytes,
      'Content-Type': contentType
    }
  };

  return new Promise((resolve, reject) => {
    let uploadedBytes = 0;
    let lastProgress = 0;

    const req = https.request(options, (res) => {
      let responseBody = '';
      res.on('data', chunk => responseBody += chunk);
      res.on('end', () => {
        if (res.statusCode >= 200 && res.statusCode < 300) {
          console.log(`  -> Sucesso! HTTP ${res.statusCode} (ETag: ${res.headers.etag || 'ok'})`);
          resolve({ statusCode: res.statusCode, etag: res.headers.etag });
        } else {
          console.error(`  -> Falha no upload: HTTP ${res.statusCode}`);
          if (responseBody) console.error(`  -> Resposta: ${responseBody}`);
          reject(new Error(`Upload failed with status ${res.statusCode}`));
        }
      });
    });

    req.on('error', (err) => {
      console.error(`  -> Erro de rede: ${err.message}`);
      reject(err);
    });

    const fileStream = fs.createReadStream(srcPath, { highWaterMark: 1024 * 1024 });

    fileStream.on('data', (chunk) => {
      uploadedBytes += chunk.length;
      const progress = Math.floor((uploadedBytes / totalBytes) * 100);
      if (progress >= lastProgress + 10 || uploadedBytes === totalBytes) {
        lastProgress = progress;
        const uploadedMB = (uploadedBytes / (1024 * 1024)).toFixed(1);
        process.stdout.write(`\r  Progresso: ${progress}% (${uploadedMB}/${sizeMB} MB)...`);
      }
    });

    fileStream.on('end', () => {
      process.stdout.write('\n  Aguardando confirmacao do Cloudflare R2...\n');
    });

    fileStream.pipe(req);
  });
}

async function listObjects(prefix) {
  const now = new Date();
  const amzDate = now.toISOString().replace(/[:-]|\.\d{3}/g, '');
  const dateStamp = amzDate.substring(0, 8);
  const region = 'auto';
  const service = 's3';

  const canonicalUri = `/${bucket}`;
  const canonicalQueryString = `list-type=2&prefix=${encodeURIComponent(prefix)}`;
  const url = new URL(`${endpoint}${canonicalUri}?${canonicalQueryString}`);
  const payloadHash = crypto.createHash('sha256').update('').digest('hex');

  const canonicalHeaders = `host:${url.host}\nx-amz-content-sha256:${payloadHash}\nx-amz-date:${amzDate}\n`;
  const signedHeaders = 'host;x-amz-content-sha256;x-amz-date';

  const canonicalRequest = [
    'GET',
    canonicalUri,
    canonicalQueryString,
    canonicalHeaders,
    signedHeaders,
    payloadHash
  ].join('\n');

  const credentialScope = `${dateStamp}/${region}/${service}/aws4_request`;
  const stringToSign = [
    'AWS4-HMAC-SHA256',
    amzDate,
    credentialScope,
    crypto.createHash('sha256').update(canonicalRequest).digest('hex')
  ].join('\n');

  const signingKey = getSignatureKey(secretAccessKey, dateStamp, region, service);
  const signature = crypto.createHmac('sha256', signingKey).update(stringToSign).digest('hex');
  const authHeader = `AWS4-HMAC-SHA256 Credential=${accessKeyId}/${credentialScope}, SignedHeaders=${signedHeaders}, Signature=${signature}`;

  return new Promise((resolve, reject) => {
    const req = https.request({
      method: 'GET',
      hostname: url.hostname,
      port: 443,
      path: `${url.pathname}?${canonicalQueryString}`,
      headers: {
        'Host': url.host,
        'x-amz-date': amzDate,
        'x-amz-content-sha256': payloadHash,
        'Authorization': authHeader
      }
    }, (res) => {
      let data = '';
      res.on('data', c => data += c);
      res.on('end', () => {
        if (res.statusCode >= 200 && res.statusCode < 300) {
          const keys = [...data.matchAll(/<Key>(.*?)<\/Key>/g)].map(m => m[1]);
          resolve(keys);
        } else {
          reject(new Error(`ListObjects failed: HTTP ${res.statusCode}`));
        }
      });
    });
    req.on('error', reject);
    req.end();
  });
}

async function deleteObject(key) {
  const now = new Date();
  const amzDate = now.toISOString().replace(/[:-]|\.\d{3}/g, '');
  const dateStamp = amzDate.substring(0, 8);
  const region = 'auto';
  const service = 's3';

  const encodedKey = key.split('/').map(encodeURIComponent).join('/');
  const canonicalUri = `/${bucket}/${encodedKey}`;
  const url = new URL(`${endpoint}${canonicalUri}`);
  const payloadHash = crypto.createHash('sha256').update('').digest('hex');

  const canonicalHeaders = `host:${url.host}\nx-amz-content-sha256:${payloadHash}\nx-amz-date:${amzDate}\n`;
  const signedHeaders = 'host;x-amz-content-sha256;x-amz-date';

  const canonicalRequest = [
    'DELETE',
    canonicalUri,
    '',
    canonicalHeaders,
    signedHeaders,
    payloadHash
  ].join('\n');

  const credentialScope = `${dateStamp}/${region}/${service}/aws4_request`;
  const stringToSign = [
    'AWS4-HMAC-SHA256',
    amzDate,
    credentialScope,
    crypto.createHash('sha256').update(canonicalRequest).digest('hex')
  ].join('\n');

  const signingKey = getSignatureKey(secretAccessKey, dateStamp, region, service);
  const signature = crypto.createHmac('sha256', signingKey).update(stringToSign).digest('hex');
  const authHeader = `AWS4-HMAC-SHA256 Credential=${accessKeyId}/${credentialScope}, SignedHeaders=${signedHeaders}, Signature=${signature}`;

  return new Promise((resolve, reject) => {
    const req = https.request({
      method: 'DELETE',
      hostname: url.hostname,
      port: 443,
      path: canonicalUri,
      headers: {
        'Host': url.host,
        'x-amz-date': amzDate,
        'x-amz-content-sha256': payloadHash,
        'Authorization': authHeader
      }
    }, (res) => {
      res.resume();
      res.on('end', () => {
        if (res.statusCode >= 200 && res.statusCode < 300) {
          resolve();
        } else {
          reject(new Error(`Delete failed for ${key}: HTTP ${res.statusCode}`));
        }
      });
    });
    req.on('error', reject);
    req.end();
  });
}

function parseSemver(v) {
  const match = v.match(/^v?(\d+)\.(\d+)\.(\d+)$/);
  if (!match) return [0, 0, 0];
  return [parseInt(match[1], 10), parseInt(match[2], 10), parseInt(match[3], 10)];
}

function compareSemverDesc(a, b) {
  const [aMaj, aMin, aPatch] = parseSemver(a);
  const [bMaj, bMin, bPatch] = parseSemver(b);
  if (aMaj !== bMaj) return bMaj - aMaj;
  if (aMin !== bMin) return bMin - aMin;
  return bPatch - aPatch;
}

async function pruneOldReleases(maxCount = 5) {
  console.log(`\nVerificando politica de retencao no Cloudflare R2 (limite de ${maxCount} versoes)...`);
  const keys = await listObjects('releases/');

  const releases = new Map();
  for (const k of keys) {
    const match = k.match(/^releases\/([^/]+)\//);
    if (match) {
      const tag = match[1];
      if (!releases.has(tag)) releases.set(tag, []);
      releases.get(tag).push(k);
    }
  }

  const sortedTags = Array.from(releases.keys()).sort(compareSemverDesc);
  console.log(`  Versoes registradas no bucket (${sortedTags.length}): ${sortedTags.join(', ')}`);

  if (sortedTags.length > maxCount) {
    const tagsToDelete = sortedTags.slice(maxCount);
    console.log(`  -> Excedeu o limite de ${maxCount}. Removendo as ${tagsToDelete.length} versao(oes) mais antiga(s): ${tagsToDelete.join(', ')}...`);
    for (const tag of tagsToDelete) {
      const files = releases.get(tag) || [];
      for (const file of files) {
        console.log(`    Deletando arquivo antigo: ${file}...`);
        await deleteObject(file);
      }
    }
    console.log(`  Retencao concluida: apenas as ${maxCount} versoes mais recentes estao ativas no bucket.`);
  } else {
    console.log(`  Armazenamento sob controle: ${sortedTags.length}/${maxCount} versoes ocupadas.`);
  }
}

async function uploadFileWithRetry(srcPath, destKey, contentType, retries = 3) {
  for (let attempt = 1; attempt <= retries; attempt++) {
    try {
      return await uploadFile(srcPath, destKey, contentType);
    } catch (err) {
      if (attempt < retries) {
        console.warn(`\n  -> [Aviso] Falha transitória (${err.message}). Tentando novamente (${attempt}/${retries}) em 5s...`);
        await new Promise((resolve) => setTimeout(resolve, 5000));
      } else {
        throw err;
      }
    }
  }
}

async function main() {
  const isGzip = fileName.endsWith('.tar.gz') || fileName.endsWith('.gz');
  const contentType = isGzip ? 'application/gzip' : 'application/octet-stream';

  await uploadFileWithRetry(resolvedPath, targetKey, contentType);

  // If a corresponding .sha256 exists, upload it as well
  const shaPath = `${resolvedPath}.sha256`;
  if (fs.existsSync(shaPath)) {
    const shaKey = `${targetKey}.sha256`;
    await uploadFileWithRetry(shaPath, shaKey, 'text/plain');
  }

  // Enforce retention policy (keep strictly the 5 newest versions)
  await pruneOldReleases(maxReleases);

  console.log('\nUpload e politica de retencao concluidos com exito no Cloudflare R2!');
}

main().catch((err) => {
  console.error('\nErro fatal:', err.message);
  process.exit(1);
});
