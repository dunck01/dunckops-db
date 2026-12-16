#!/usr/bin/env bash
set -euo pipefail

LOG_CONTAINER="soak-populator"
LOG_FILE="/var/log/dunckops/soak-populator.jsonl"

echo "=================================================================="
echo ">>> RELATÓRIO DE STATUS DO TESTE DE SOAK MULTI-ENGINE (24H)   <<<"
echo ">>> Horário Atual: $(date -u '+%Y-%m-%d %H:%M:%S UTC')              <<<"
echo "=================================================================="

# 1. Status dos Containers
echo -e "\n1. STATUS DOS CONTAINERS:"
docker ps --filter "name=soak-" --format "table {{.Names}}\t{{.Status}}\t{{.Ports}}"

# 2. Uso de Recursos da VPS
echo -e "\n2. RECURSOS DO SISTEMA NA VPS:"
free -h
df -h /

# 3. Métricas de Inserção por Engine
echo -e "\n3. TOTAL DE TRANSAÇÕES AUDITADAS PELO POPULADOR:"
if docker exec "$LOG_CONTAINER" test -f "$LOG_FILE" >/dev/null 2>&1; then
    docker exec "$LOG_CONTAINER" node -e "
      const fs = require('fs');
      const readline = require('readline');

      async function processLog() {
        const fileStream = fs.createReadStream('$LOG_FILE');
        const rl = readline.createInterface({ input: fileStream, crlfDelay: Infinity });

        const stats = {};
        let totalLines = 0;
        let firstTimestamp = null;
        let lastTimestamp = null;

        for await (const line of rl) {
          if (!line.trim()) continue;
          totalLines++;
          try {
            const entry = JSON.parse(line);
            if (!firstTimestamp) firstTimestamp = entry.timestamp;
            lastTimestamp = entry.timestamp;

            if (!stats[entry.engine]) {
              stats[entry.engine] = { ok: 0, errors: 0, lastCount: 0, lastSha: '', avgLatency: 0, totalLatency: 0 };
            }
            if (entry.status === 'OK') {
              stats[entry.engine].ok++;
              stats[entry.engine].lastCount = entry.accumulated_rows;
              stats[entry.engine].lastSha = entry.checksum_sha256;
              stats[entry.engine].totalLatency += (entry.latency_ms || 0);
            } else {
              stats[entry.engine].errors++;
            }
          } catch (e) {}
        }

        console.log('Início do Teste: ' + (firstTimestamp || 'N/A'));
        console.log('Última Inserção: ' + (lastTimestamp || 'N/A'));
        console.log('----------------------------------------------------------------------------------------------------');
        console.log('ENGINE'.padEnd(16) + ' | ' + 'SUCESSO'.padEnd(10) + ' | ' + 'FALHAS'.padEnd(8) + ' | ' + 'LINHAS NO BANCO'.padEnd(16) + ' | ' + 'LATÊNCIA MÉDIA'.padEnd(15) + ' | ' + 'ÚLTIMO HASH SHA-256');
        console.log('----------------------------------------------------------------------------------------------------');

        for (const [engine, data] of Object.entries(stats)) {
          const avg = data.ok > 0 ? (data.totalLatency / data.ok).toFixed(1) + 'ms' : '0ms';
          console.log(
            engine.padEnd(16) + ' | ' +
            data.ok.toString().padEnd(10) + ' | ' +
            data.errors.toString().padEnd(8) + ' | ' +
            data.lastCount.toString().padEnd(16) + ' | ' +
            avg.padEnd(15) + ' | ' +
            data.lastSha.substring(0, 16) + '...'
          );
        }
        console.log('----------------------------------------------------------------------------------------------------');
      }

      processLog();
    "
else
    echo "Aviso: Arquivo de log ainda não gerado ou container em inicialização."
fi

echo -e "\n=================================================================="
