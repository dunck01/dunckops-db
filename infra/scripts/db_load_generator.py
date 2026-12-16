import os
import random
import time
from datetime import datetime

import psycopg2

# Connection string do banco de testes (dunckops-docker)
DB_CONNECTION = os.environ.get(
    "DB_CONNECTION",
    "postgresql://prd-connect:prd-connect@localhost:23788/prd-connect",
)
DURATION_MINUTES = 10
INTERVAL_SECONDS = 10

print(f"Iniciando gerador de carga contínua por {DURATION_MINUTES} minutos...")
print(f"Inserções a cada {INTERVAL_SECONDS} segundos em: {DB_CONNECTION}")

try:
    conn = psycopg2.connect(DB_CONNECTION)
    cursor = conn.cursor()

    # Criar tabela de teste se não existir
    cursor.execute("""
        CREATE TABLE IF NOT EXISTS test_load_events (
            id SERIAL PRIMARY KEY,
            created_at TIMESTAMP WITHOUT TIME ZONE DEFAULT NOW(),
            payload VARCHAR(255)
        );
    """)
    conn.commit()

    start_time = time.time()
    end_time = start_time + (DURATION_MINUTES * 60)
    count = 0

    while time.time() < end_time:
        payload_data = (
            f"Simulated Event #{count} - Random data: {random.randint(1000, 9999)}"
        )
        cursor.execute(
            "INSERT INTO test_load_events (payload) VALUES (%s)", (payload_data,)
        )
        conn.commit()
        count += 1

        elapsed = int(time.time() - start_time)
        print(
            f"[{datetime.now().strftime('%H:%M:%S')}] Inserido registro #{count} (Tempo decorrido: {elapsed}s)"
        )

        time.sleep(INTERVAL_SECONDS)

    print(f"Gerador concluído com sucesso! Total de {count} inserções realizadas.")
    cursor.close()
    conn.close()
except Exception as ex:
    print(f"Erro ao executar gerador de carga: {ex}")
