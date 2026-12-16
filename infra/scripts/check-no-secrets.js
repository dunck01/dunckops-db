const { execFileSync } = require("node:child_process");
const fs = require("node:fs");
const path = require("node:path");

const root = path.resolve(__dirname, "..", "..");

const patterns = [
  {
    name: "Neon token",
    regex: /npg_[A-Za-z0-9]{12,}/
  },
  {
    name: "AWS access key",
    regex: /AKIA[0-9A-Z]{16}/
  },
  {
    name: "Private key",
    regex: /-----BEGIN (RSA |EC |OPENSSH |)PRIVATE KEY-----/
  },
  {
    name: "PostgreSQL URL with concrete password",
    regex: /postgres(?:ql)?:\/\/[^\s:@<>]+:[^\s:@<>]+@/i
  },
  {
    name: "Literal script decryption key",
    files: /\.(?:mjs|cjs|js)$/i,
    regex: /\b(?:encryption_?key|rawKey|master_?key)\s*[:=]\s*(?:Buffer\.from\(\s*)?(['"])[^'"\r\n]+\1/i
  },
  {
    name: "Literal encrypted script payload",
    files: /\.(?:mjs|cjs|js)$/i,
    regex: /\b(?:encryptedValue|encryptedParameters|encryptedPayload)\s*[:=]\s*(['"])[A-Za-z0-9+/=_:.-]{24,}\1/i
  },
  {
    name: "Literal script credential",
    files: /\.(?:mjs|cjs|js)$/i,
    regex: /\b(?:password|dbPassword|agentKey|apiKey)\s*[:=]\s*(['"])[^'"\r\n]+\1/i
  },
  {
    name: "Literal agent authentication header",
    files: /\.(?:mjs|cjs|js)$/i,
    regex: /['"]X-Agent-Key['"]\s*:\s*(['"])[^'"\r\n]+\1/i
  },
  {
    name: "Literal browser login credential",
    files: /\.(?:mjs|cjs|js)$/i,
    regex: /\.fill\(\s*(['"])[^\r\n]*?(?:email|password)[^\r\n]*?\1\s*,\s*(['"])[^'"\r\n]+\2/i
  },
  {
    name: "Literal browser locator credential",
    files: /\.(?:mjs|cjs|js)$/i,
    regex: /\.locator\(\s*(['"])[^\r\n]*?password[^\r\n]*?\1\s*\)\.fill\(\s*(['"])[^'"\r\n]+\2/i
  }
];

const allowedUrlCredentials = new Set([
  "<user>:<password>",
  "%3Cuser%3E:%3Cpassword%3E",
  "user:pass",
  "admin:secret",
  "{Uri.EscapeDataString(username)}:{Uri.EscapeDataString(password)}",
  "{Uri.EscapeDataString(engineUser)}:{Uri.EscapeDataString(enginePass)}",
  "{Uri.EscapeDataString(request.NewUser)}:{Uri.EscapeDataString(request.NewPassword)}",
  "{escapedUser}:{escapedPass}",
  "{user}:{pass}",
  "${user}:${password}",
  "dbpitr-docker:dbpitr-docker",
  "postgres:postgres",
  "prd-connect:prd-connect"
]);

const excludedPathFragments = [
  "graphify-out/",
  "node_modules/",
];

const listCandidateFiles = () => {
  const output = execFileSync("git", ["ls-files", "--cached", "--others", "--exclude-standard"], {
    cwd: root,
    encoding: "utf8"
  });

  return output
    .split(/\r?\n/)
    .filter(Boolean)
    .filter((file) => !file.includes("node_modules/"))
    .filter((file) => !file.endsWith("package-lock.json"))
    .filter((file) => !excludedPathFragments.some((fragment) => file.includes(fragment)));
};

const findings = [];

for (const relativeFile of listCandidateFiles()) {
  const absoluteFile = path.join(root, relativeFile);

  if (!fs.existsSync(absoluteFile) || fs.statSync(absoluteFile).isDirectory()) {
    continue;
  }

  // Credential containers are rejected by path, without reading binary key material.
  if (/\.(?:pfx|p12)$/i.test(relativeFile)) {
    findings.push(`${relativeFile} Binary certificate credential container`);
    continue;
  }

  const content = fs.readFileSync(absoluteFile, "utf8");

  for (const { name, regex, files } of patterns) {
    if (files && !files.test(relativeFile)) continue;
    for (const match of content.matchAll(new RegExp(regex.source, regex.flags + "g"))) {
      const line = content.slice(0, match.index).split(/\r?\n/).length;
      // Only exact known URL credential pairs are placeholders. Tokens/keys have no exceptions.
      if (name === "PostgreSQL URL with concrete password"
        && allowedUrlCredentials.has(match[0].replace(/^postgres(?:ql)?:\/\//i, "").slice(0, -1))) continue;
      findings.push(`${relativeFile}:${line} ${name}`);
    }
  }
}

if (findings.length > 0) {
  console.error("Potential real secrets found in versionable files:");
  for (const finding of findings) {
    console.error(`- ${finding}`);
  }
  process.exit(1);
}

console.log("No potential real secrets found in versionable files.");
