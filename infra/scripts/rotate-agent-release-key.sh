#!/usr/bin/env bash
# Generates a new remote Docker Agent release signing key and makes it the built-in trust anchor.
# The private key stays outside the repository (never commit it); the public key goes to
# infra/offline/agent-release-public.pem and AgentReleaseApproval.cs. Installations trust the new
# key from the release whose API image carries it, so rotation needs no action on existing installs.
# Usage: rotate-agent-release-key.sh <key-id>   (e.g. myorg-release-2027)
set -euo pipefail

key_id="${1:-}"
if ! [[ "$key_id" =~ ^[a-zA-Z0-9_-]{1,64}$ ]]; then
    echo "Uso: $0 <key-id>  (letras, numeros, - e _; ate 64 caracteres)" >&2
    exit 1
fi

root="$(cd "$(dirname "$0")/../.." && pwd)"
key_file="${AGENT_RELEASE_SIGNING_KEY_FILE:-$HOME/.config/dunckops/agent-release-signing-key.pem}"
source_file="$root/apps/api-dotnet/DunckOps.Infrastructure/Services/AgentReleaseApproval.cs"
public_file="$root/infra/offline/agent-release-public.pem"

if [ -e "$key_file" ]; then
    echo "ERRO: $key_file ja existe. Mova a chave atual antes de gerar outra." >&2
    exit 1
fi

umask 077
mkdir -p "$(dirname "$key_file")"
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:3072 -out "$key_file" 2> /dev/null
chmod 600 "$key_file"
openssl pkey -in "$key_file" -pubout -out "$public_file"
chmod 644 "$public_file"

KEY_ID="$key_id" PUBLIC_FILE="$public_file" SOURCE_FILE="$source_file" python3 - << 'EOF'
import os, re
pem = open(os.environ["PUBLIC_FILE"]).read().strip().replace("\n", "\\n")
path = os.environ["SOURCE_FILE"]
source = open(path).read()
pattern = r'\["[A-Za-z0-9_-]{1,64}"\] = "-----BEGIN PUBLIC KEY-----[^"]*-----END PUBLIC KEY-----",'
entry = '["' + os.environ["KEY_ID"] + '"] = "' + pem + '",'
updated, count = re.subn(pattern, lambda _: entry, source)
if count != 1:
    raise SystemExit("ERRO: esperado exatamente um trust anchor embutido em AgentReleaseApproval.cs.")
open(path, "w").write(updated)
EOF

echo "Chave privada: $key_file (fora do Git)."
echo "Trust anchor atualizado para '$key_id'. Commite infra/offline/agent-release-public.pem e AgentReleaseApproval.cs antes do proximo release."
