// Offline release tooling. No key generation, registry push, deployment, or shell execution.
import { readFile, writeFile } from 'node:fs/promises';
import { createPrivateKey, sign, constants } from 'node:crypto';
const [manifestPath, outputPath, keyId] = process.argv.slice(2);
if (!manifestPath || !outputPath || !/^[a-zA-Z0-9_-]{1,64}$/.test(keyId ?? '') || !process.env.AGENT_RELEASE_SIGNING_KEY_FILE)
  throw new Error('Usage: sign-agent-release.mjs manifest.json envelope.json key-id; configure AGENT_RELEASE_SIGNING_KEY_FILE securely.');
const payload = await readFile(manifestPath);
const parsed = JSON.parse(payload.toString('utf8'));
if (payload.length > 8192 || parsed.schema !== 1 || parsed.protocolVersion !== 1 || !['amd64', 'arm64'].includes(parsed.architecture))
  throw new Error('Invalid release manifest.');
const keyBytes = await readFile(process.env.AGENT_RELEASE_SIGNING_KEY_FILE);
try {
  const key = createPrivateKey(keyBytes);
  if (key.asymmetricKeyType !== 'rsa' || key.asymmetricKeyDetails.modulusLength < 3072) throw new Error('RSA >= 3072 bits required.');
  const signature = sign('sha256', payload, { key, padding: constants.RSA_PKCS1_PSS_PADDING, saltLength: constants.RSA_PSS_SALTLEN_DIGEST });
  await writeFile(outputPath, JSON.stringify({ keyId, payload: payload.toString('base64'), signature: signature.toString('base64') }), { flag: 'wx', mode: 0o600 });
} finally { keyBytes.fill(0); }
