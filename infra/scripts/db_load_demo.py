import argparse
import os
import random
import sys
import time
from datetime import datetime
from urllib.parse import urlsplit, urlunsplit

import psycopg2


DEFAULT_CONNECTION = ""


def parse_args():
    parser = argparse.ArgumentParser(
        description="Valida pg_stat_statements e gera carga para a tela de desempenho de queries."
    )
    parser.add_argument(
        "--connection",
        default=os.environ.get("QUERY_PERFORMANCE_DB_URL", DEFAULT_CONNECTION),
        help="URL ou DSN PostgreSQL. Também pode ser definida por QUERY_PERFORMANCE_DB_URL.",
    )
    parser.add_argument(
        "--duration",
        type=float,
        default=11,
        help="Duração da carga em minutos (padrão: 11, suficiente para dois ciclos).",
    )
    parser.add_argument(
        "--interval",
        type=float,
        default=1,
        help="Intervalo entre ciclos de carga em segundos (padrão: 1).",
    )
    parser.add_argument(
        "--create-extension",
        action="store_true",
        help="Tenta criar pg_stat_statements caso a extensão ainda não exista.",
    )
    parser.add_argument(
        "--check-only",
        action="store_true",
        help="Valida conexão e pg_stat_statements sem gerar carga.",
    )
    return parser.parse_args()


def mask_connection(connection_string):
    try:
        parsed = urlsplit(connection_string)
        if parsed.scheme not in {"postgres", "postgresql"} or not parsed.netloc:
            return "<connection string configurada>"
        if parsed.password is None:
            return connection_string

        hostname = parsed.hostname or ""
        port = f":{parsed.port}" if parsed.port else ""
        username = f"{parsed.username}:***@" if parsed.username else ""
        return urlunsplit(
            (
                parsed.scheme,
                f"{username}{hostname}{port}",
                parsed.path,
                parsed.query,
                parsed.fragment,
            )
        )
    except ValueError:
        return "<connection string configurada>"


def validate_pg_stat_statements(cursor, create_extension):
    cursor.execute("SHOW shared_preload_libraries")
    preload_libraries = {
        item.strip() for item in cursor.fetchone()[0].split(",") if item.strip()
    }
    if "pg_stat_statements" not in preload_libraries:
        raise RuntimeError(
            "pg_stat_statements não está em shared_preload_libraries. "
            "Configure o preload e reinicie o PostgreSQL antes de executar a carga."
        )

    cursor.execute(
        "SELECT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'pg_stat_statements')"
    )
    if not cursor.fetchone()[0]:
        if not create_extension:
            raise RuntimeError(
                "A extensão pg_stat_statements não existe neste database. "
                "Execute novamente com --create-extension ou rode "
                "CREATE EXTENSION pg_stat_statements como administrador."
            )
        cursor.execute("CREATE EXTENSION pg_stat_statements")

    cursor.execute("SELECT count(*) FROM pg_stat_statements")
    cursor.fetchone()


def prepare_workload(cursor):
    cursor.execute(
        """
        CREATE TABLE IF NOT EXISTS pitr_query_performance_demo (
            id BIGSERIAL PRIMARY KEY,
            created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
            event_type VARCHAR(30) NOT NULL,
            payload VARCHAR(200) NOT NULL,
            random_value NUMERIC(10, 2) NOT NULL
        )
        """
    )


def run_workload(cursor, duration_minutes, interval_seconds):
    started_at = time.monotonic()
    ends_at = started_at + duration_minutes * 60
    operations = 0
    next_progress = started_at

    while time.monotonic() < ends_at:
        random_value = round(random.uniform(1, 1000), 2)
        event_type = random.choice(("checkout", "report", "sync", "backup"))
        payload = f"query-performance-{random.randint(1000, 9999)}"

        cursor.execute(
            """
            INSERT INTO pitr_query_performance_demo (event_type, payload, random_value)
            VALUES (%s, %s, %s)
            """,
            (event_type, payload, random_value),
        )
        cursor.execute(
            """
            SELECT count(*), pg_sleep(0.02)
            FROM pitr_query_performance_demo
            WHERE random_value >= %s
            """,
            (random_value / 2,),
        )
        cursor.fetchone()
        cursor.execute(
            """
            SELECT event_type, count(*), avg(random_value)
            FROM pitr_query_performance_demo
            GROUP BY event_type
            ORDER BY count(*) DESC
            """
        )
        cursor.fetchall()
        cursor.execute(
            """
            UPDATE pitr_query_performance_demo
            SET payload = %s
            WHERE id = (SELECT max(id) FROM pitr_query_performance_demo)
            """,
            (f"{payload}-updated",),
        )

        operations += 4
        now = time.monotonic()
        if now >= next_progress:
            elapsed = int(now - started_at)
            print(
                f"[{datetime.now().strftime('%H:%M:%S')}] "
                f"{operations} operações, {elapsed}s decorridos"
            )
            next_progress = now + 30

        time.sleep(interval_seconds)

    return operations


def print_captured_queries(cursor):
    cursor.execute(
        """
        SELECT calls, round(total_exec_time::numeric, 2), left(query, 100)
        FROM pg_stat_statements
        WHERE query ILIKE %s
        ORDER BY total_exec_time DESC
        LIMIT 10
        """,
        ("%pitr_query_performance_demo%",),
    )
    rows = cursor.fetchall()
    print(
        "\nQueries da demonstração registradas no pg_stat_statements: "
        f"{len(rows)}"
    )
    for calls, total_time, query in rows:
        print(f"  {calls:>6} chamadas | {total_time:>10} ms | {query}")


def main():
    args = parse_args()
    if not args.connection.strip():
        print(
            "Erro: defina QUERY_PERFORMANCE_DB_URL no arquivo .env ou use "
            "--connection.",
            file=sys.stderr,
        )
        return 2
    if args.duration <= 0 or args.interval <= 0:
        print("Erro: --duration e --interval devem ser maiores que zero.", file=sys.stderr)
        return 2

    print("Gerador de carga para desempenho de queries")
    print(f"Banco: {mask_connection(args.connection)}")
    print(f"Duração: {args.duration:g} minuto(s); intervalo: {args.interval:g}s")

    try:
        with psycopg2.connect(args.connection) as connection:
            connection.autocommit = True
            with connection.cursor() as cursor:
                validate_pg_stat_statements(cursor, args.create_extension)
                if args.check_only:
                    print("Conexão e pg_stat_statements validados com sucesso.")
                    return 0
                prepare_workload(cursor)
                print("pg_stat_statements está operacional. Iniciando carga controlada...")
                operations = run_workload(cursor, args.duration, args.interval)
                print_captured_queries(cursor)

        print(f"\nCarga concluída: {operations} operações executadas.")
        print(
            "Mantenha a API e o Worker ativos e abra a aba após o próximo "
            "ciclo de coleta."
        )
        return 0
    except KeyboardInterrupt:
        print("\nCarga interrompida pelo usuário.")
        return 130
    except Exception as ex:
        print(f"Erro: {ex}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
