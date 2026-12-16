import { t } from '../lib/i18n';
import { useState, useEffect, useRef, useCallback, useMemo } from "react";
import { Link, useParams } from "react-router-dom";
import { isAxiosError } from "axios";
import {
  useDatabaseSchema,
  useDeleteTableRow,
  useExecuteQuery,
  useInsertTableRow,
  useUpdateTableRow,
  type DatabaseSchemaTable,
  type QueryResult,
} from "../hooks/useSqlClient";
import {
  SchemaBrowser,
  SqlEditor,
  DataGrid,
  QueryHistory,
  type QueryHistoryEntry,
} from "../components/SqlClientComponents";
import { useConfirmDialog } from "../components/ui/ConfirmDialog";
import { useToast } from "../contexts/ToastContext";
import { useMe } from "../hooks/useAuth";
import { useDatabaseAccess } from "../hooks/useUsers";
import {
  Table as TableIcon,
  History,
  AlertTriangle,
  PanelLeftClose,
  PanelLeftOpen,
  ArrowLeft,
  Code2,
} from "lucide-react";
import { Button } from "../components/ui/Button";
import { getApiErrorMessage } from "../lib/apiError";

const HISTORY_KEY = "sql_query_history";
const MAX_HISTORY = 50;

function loadHistory(): QueryHistoryEntry[] {
  try {
    const raw = localStorage.getItem(HISTORY_KEY);
    if (!raw) return [];
    return (
      JSON.parse(raw) as Array<
        Omit<QueryHistoryEntry, "executedAt"> & { executedAt: string }
      >
    ).map((e) => ({ ...e, executedAt: new Date(e.executedAt) }));
  } catch {
    return [];
  }
}

function saveHistory(history: QueryHistoryEntry[]) {
  localStorage.setItem(
    HISTORY_KEY,
    JSON.stringify(history.slice(0, MAX_HISTORY)),
  );
}

function maskSensitiveSql(query: string) {
  return query
    .replace(
      /\b(password|passwd|pwd|secret|token|api[_-]?key)\b\s*=\s*('[^']*'|"[^"]*"|[^\s,;)]+)/gi,
      "$1 = ***",
    )
    .replace(
      /\b(password|passwd|pwd|secret|token|api[_-]?key)\b\s+('[^']*'|"[^"]*"|[^\s,;)]+)/gi,
      "$1 ***",
    );
}

function quoteIdentifier(value: string) {
  return `"${value.replace(/"/g, '""')}"`;
}

interface SqlClientPageProps {
  supportsSqlClient?: boolean;
  supportsSchemaBrowser?: boolean;
  fullscreen?: boolean;
  backTo?: string;
  databaseName?: string;
  engine?: string | number;
}

export function SqlClientPage({
  supportsSqlClient = true,
  supportsSchemaBrowser = true,
  fullscreen = false,
  backTo,
  databaseName,
  engine,
}: SqlClientPageProps) {
  const { id } = useParams<{ id: string }>();
  const normEngineStr = String(engine ?? "").toLowerCase();
  const isMongo = normEngineStr === "1" || normEngineStr === "mongodb" || normEngineStr === "mongo";
  // CQL has no EXPLAIN; writes go through the primary-key table editor.
  const isCql = normEngineStr === "5" || normEngineStr === "cassandra";
  const supportsExplain = !isMongo && !isCql;
  const { data: me, isLoading: isMeLoading } = useMe();
  const { data: databaseAccess, isLoading: isAccessLoading } = useDatabaseAccess(
    me?.user?.id,
  );
  const currentPermissions = databaseAccess?.items.find(
    (grant) => grant.databaseInstanceId === id,
  )?.permissions;
  const canReadData =
    me?.member?.role === "owner" ||
    me?.member?.role === "admin" ||
    currentPermissions?.includes("data:read") === true;
  const canWriteData =
    me?.member?.role === "owner" ||
    me?.member?.role === "admin" ||
    currentPermissions?.includes("data:write") === true;
  const { data: schema } = useDatabaseSchema(
    supportsSchemaBrowser && canReadData ? id : undefined,
  );
  const executeQuery = useExecuteQuery();
  const updateTableRow = useUpdateTableRow();
  const insertTableRow = useInsertTableRow();
  const deleteTableRow = useDeleteTableRow();
  const { error: toastError, success: toastSuccess } = useToast();
  const { confirm: rowConfirm, dialog: rowConfirmDialog } = useConfirmDialog();

  const [query, setQuery] = useState("");
  const [result, setResult] = useState<QueryResult | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [editorHeight, setEditorHeight] = useState(260);
  const [activeTab, setActiveTab] = useState<"data">("data");
  const [isExplain, setIsExplain] = useState(false);
  const [showHistory, setShowHistory] = useState(false);
  const [showSchemaBrowser, setShowSchemaBrowser] = useState(true);
  const [showEditor, setShowEditor] = useState(!fullscreen);
  const [selectedTableKey, setSelectedTableKey] = useState<string | null>(null);
  const [selectedTable, setSelectedTable] =
    useState<DatabaseSchemaTable | null>(null);
  const [history, setHistory] = useState<QueryHistoryEntry[]>(loadHistory);

  // AbortController for query cancellation
  const abortRef = useRef<AbortController | null>(null);

  const [isFetchingMore, setIsFetchingMore] = useState(false);
  const [lastBatchCount, setLastBatchCount] = useState(0);
  const [lastExecutedQuery, setLastExecutedQuery] = useState("");

  const addToHistory = useCallback(
    (q: string, rowCount: number | undefined, success: boolean) => {
      const entry: QueryHistoryEntry = {
        id: crypto.randomUUID(),
        query: maskSensitiveSql(q.trim()),
        executedAt: new Date(),
        rowCount,
        success,
      };
      setHistory((prev) => {
        const next = [entry, ...prev].slice(0, MAX_HISTORY);
        saveHistory(next);
        return next;
      });
    },
    [],
  );

  const executeRaw = useCallback(
    (q: string, explain = false) => {
      if (!id || !q.trim() || !canReadData) return;
      if (!supportsSqlClient) {
        setError(isMongo ? t("Execução de consultas não é suportada para esta engine.") : t("Execução SQL não é suportada para esta engine."));
        return;
      }

      abortRef.current?.abort();
      const controller = new AbortController();
      abortRef.current = controller;
      const finalQuery = explain ? `EXPLAIN ${q}` : q;

      setError(null);
      setIsExplain(explain);

      executeQuery.mutate(
        {
          id,
          query: finalQuery,
          readOnly: true,
          signal: controller.signal,
        },
        {
          onSuccess: (data) => {
            if (abortRef.current !== controller) return;
            if (abortRef.current === controller) abortRef.current = null;
            setResult(data);
            setLastBatchCount(data.rows.length);
            setLastExecutedQuery(q);
            setActiveTab("data");
            addToHistory(q, data.rowCount, true);
            if (!explain)
              toastSuccess(
                isMongo ? t("Consulta executada") : t("Query executada"),
                `${data.rowCount} ${data.rowCount === 1 ? (isMongo ? t("documento retornado") : t("registro retornado")) : (isMongo ? t("documentos retornados") : t("registros retornados"))}`,
              );
          },
          onError: (err: unknown) => {
            if (abortRef.current !== controller) return;
            if (abortRef.current === controller) abortRef.current = null;
            if (
              isAxiosError(err) &&
              (err.name === "CanceledError" || err.code === "ERR_CANCELED")
            ) {
              setError(isMongo ? t("Consulta cancelada pelo usuário.") : t("Query cancelada pelo usuário."));
              return;
            }
            const msg = getApiErrorMessage(err, isMongo ? t("Erro ao executar consulta.") : t("Erro ao executar query."));
            setError(msg);
            setActiveTab("data");
            addToHistory(q, undefined, false);
            toastError(isMongo ? t("Erro na consulta") : t("Erro na query"), msg);
          },
        },
      );
    },
    [
      id,
      canReadData,
      supportsSqlClient,
      executeQuery,
      addToHistory,
      toastSuccess,
      toastError,
      isMongo,
    ],
  );

  const handleRunQuery = useCallback(() => {
    if (query.trim()) executeRaw(query);
  }, [query, executeRaw]);

  const handleExplain = useCallback(() => {
    if (!query.trim() || !supportsExplain) return;
    executeRaw(query, true);
  }, [query, executeRaw, supportsExplain]);

  const handleCancel = useCallback(() => {
    abortRef.current?.abort();
    abortRef.current = null;
    executeQuery.reset();
    setError(isMongo ? t("Consulta cancelada pelo usuário.") : t("Query cancelada pelo usuário."));
  }, [executeQuery, isMongo]);

  const parsePagination = useCallback((sqlQuery: string) => {
    const q = sqlQuery.trim();

    // 1. SQL standard (PostgreSQL): (OFFSET \d+ ROWS)? FETCH (FIRST|NEXT) \d+ ROWS ONLY
    const fetchMatch = q.match(/(?:OFFSET\s+(\d+)\s+ROWS\s+)?FETCH\s+(?:FIRST|NEXT)\s+(\d+)\s+ROWS\s+ONLY;?\s*$/i);
    if (fetchMatch) {
      const currentOffset = fetchMatch[1] ? parseInt(fetchMatch[1], 10) : 0;
      const limit = parseInt(fetchMatch[2], 10);
      return {
        type: 'fetch',
        limit,
        currentOffset,
        replace: (nextOffset: number) =>
          q.replace(/(?:OFFSET\s+\d+\s+ROWS\s+)?FETCH\s+(?:FIRST|NEXT)\s+\d+\s+ROWS\s+ONLY;?\s*$/i, `OFFSET ${nextOffset} ROWS FETCH NEXT ${limit} ROWS ONLY;`),
        remove: () =>
          q.replace(/(?:OFFSET\s+\d+\s+ROWS\s+)?FETCH\s+(?:FIRST|NEXT)\s+\d+\s+ROWS\s+ONLY;?\s*$/i, ";")
      };
    }

    // 2. PostgreSQL / MySQL / MariaDB: LIMIT \d+ (OFFSET \d+)?
    const limitMatch = q.match(/LIMIT\s+(\d+)(?:\s+OFFSET\s+(\d+))?;?\s*$/i);
    if (limitMatch) {
      const limit = parseInt(limitMatch[1], 10);
      const currentOffset = limitMatch[2] ? parseInt(limitMatch[2], 10) : 0;
      return {
        type: 'limit',
        limit,
        currentOffset,
        replace: (nextOffset: number) =>
          q.replace(/LIMIT\s+\d+(?:\s+OFFSET\s+\d+)?;?\s*$/i, `LIMIT ${limit} OFFSET ${nextOffset};`),
        remove: () =>
          q.replace(/LIMIT\s+\d+(?:\s+OFFSET\s+\d+)?;?\s*$/i, ";")
      };
    }

    // 3. MongoDB: .skip(\d+).limit(\d+) ou .limit(\d+)
    const mongoMatch = q.match(/\.(?:skip\((\d+)\)\.)?limit\((\d+)\);?\s*$/i);
    if (mongoMatch) {
      const currentOffset = mongoMatch[1] ? parseInt(mongoMatch[1], 10) : 0;
      const limit = parseInt(mongoMatch[2], 10);
      return {
        type: 'mongo',
        limit,
        currentOffset,
        replace: (nextOffset: number) =>
          q.replace(/\.(?:skip\(\d+\)\.)?limit\(\d+\);?\s*$/i, `.skip(${nextOffset}).limit(${limit});`),
        remove: () =>
          q.replace(/\.(?:skip\(\d+\)\.)?limit\(\d+\);?\s*$/i, ";")
      };
    }

    return null;
  }, []);

  const handleSelectTable = useCallback(
    (table: DatabaseSchemaTable) => {
      const normEngine = String(engine ?? "").toLowerCase();
      const isMySql = normEngine === "2" || normEngine === "3" || normEngine === "mysql" || normEngine === "mariadb";
      const isMongo = normEngine === "1" || normEngine === "mongodb" || normEngine === "mongo";

      let tableQuery: string;
      if (isMongo) {
        tableQuery = `db.${table.name}.find().skip(0).limit(100);`;
      } else if (isMySql) {
        tableQuery = `SELECT * FROM \`${table.schema}\`.\`${table.name}\` LIMIT 100 OFFSET 0;`;
      } else {
        tableQuery = `SELECT * FROM ${quoteIdentifier(table.schema)}.${quoteIdentifier(table.name)} LIMIT 100 OFFSET 0;`;
      }

      setSelectedTableKey(`${table.schema}.${table.name}`);
      setSelectedTable(table);
      setQuery(tableQuery);
      if (id) executeRaw(tableQuery);
    },
    [id, executeRaw, engine],
  );

  const handleRetry = useCallback(() => {
    if (query.trim()) executeRaw(query);
  }, [query, executeRaw]);

  const fetchMoreRows = useCallback(() => {
    if (!id || !canReadData || isFetchingMore || executeQuery.isPending) return;

    const currentQuery = lastExecutedQuery || query;
    if (!currentQuery.trim()) return;

    const pagination = parsePagination(currentQuery);
    if (!pagination) return;

    const currentLoadedCount = result?.rows.length ?? 0;
    const nextOffset = pagination.currentOffset + currentLoadedCount;
    const nextQuery = pagination.replace(nextOffset);

    setIsFetchingMore(true);
    setError(null);

    executeQuery.mutate(
      {
        id,
        query: nextQuery,
        readOnly: true,
      },
      {
        onSuccess: (data) => {
          setIsFetchingMore(false);
          setLastBatchCount(data.rows.length);
          setResult((prev) => {
            if (!prev) return data;
            return {
              ...prev,
              rows: [...prev.rows, ...data.rows],
              rowCount: prev.rowCount + data.rowCount,
              truncated: prev.truncated || data.truncated,
            };
          });
          toastSuccess(
            t("Lote carregado"),
            isMongo
              ? t("Carregados mais {{v0}} documentos. Total: {{v1}}", { v0: data.rowCount, v1: currentLoadedCount + data.rows.length })
              : t("Carregados mais {{v0}} registros. Total: {{v1}}", { v0: data.rowCount, v1: currentLoadedCount + data.rows.length }),
          );
        },
        onError: (err: unknown) => {
          setIsFetchingMore(false);
          const msg = getApiErrorMessage(err, t("Erro ao carregar mais dados."));
          setError(msg);
          toastError(t("Erro ao carregar mais dados"), msg);
        },
      },
    );
  }, [id, query, result, isFetchingMore, executeQuery, canReadData, toastSuccess, toastError, lastExecutedQuery, parsePagination, isMongo]);

  const hasMoreRows = useMemo(() => {
    if (!result || !query) return false;
    const currentQuery = lastExecutedQuery || query;
    const pagination = parsePagination(currentQuery);
    if (!pagination) return false;
    return lastBatchCount === pagination.limit;
  }, [result, query, lastBatchCount, lastExecutedQuery, parsePagination]);

  const handleExportAllRows = useCallback(
    async (format: "csv" | "json" | "markdown") => {
      if (!id || !canReadData) return;
      const currentQuery = lastExecutedQuery || query;
      if (!currentQuery.trim()) return;

      const pagination = parsePagination(currentQuery);
      const queryWithoutLimit = pagination ? pagination.remove() : currentQuery;

      toastSuccess(t("Exportando"), isMongo ? t("Buscando dados completos da coleção...") : t("Buscando dados completos da tabela..."));

      try {
        const res = await executeQuery.mutateAsync({
          id,
          query: queryWithoutLimit,
          readOnly: true,
          maxRows: 1000,
        });

        if (res && res.rows) {
          let exportText = "";
          const fields = res.fields || [];

          if (format === "json") {
            exportText = JSON.stringify(res.rows, null, 2);
          } else if (format === "csv") {
            const headers = fields.map((f) => f.name);
            const csvLines = [
              headers.join(","),
              ...res.rows.map((row) =>
                headers
                  .map((h) => {
                    const val = row[h];
                    if (val === null || val === undefined) return "";
                    const str = String(val);
                    if (str.includes(",") || str.includes('"') || str.includes("\n")) {
                      return `"${str.replace(/"/g, '""')}"`;
                    }
                    return str;
                  })
                  .join(",")
              ),
            ];
            exportText = csvLines.join("\n");
          } else if (format === "markdown") {
            const headers = fields.map((f) => f.name);
            const markdownLines = [
              `| ${headers.join(" | ")} |`,
              `| ${headers.map(() => "---").join(" | ")} |`,
              ...res.rows.map((row) =>
                `| ${headers
                  .map((h) => {
                    const val = row[h];
                    if (val === null || val === undefined) return "NULL";
                    return String(val).replace(/\|/g, "\\|");
                  })
                  .join(" | ")} |`
              ),
            ];
            exportText = markdownLines.join("\n");
          }

          const ext = format === "markdown" ? "md" : format;
          const mime = format === "json" ? "application/json" : "text/plain";
          const filename = `${selectedTable ? selectedTable.name : "export"}_${res.truncated ? "first_1000" : "all"}.${ext}`;

          const blob = new Blob([exportText], { type: mime });
          const url = URL.createObjectURL(blob);
          const link = document.createElement('a');
          link.href = url;
          link.download = filename;
          document.body.appendChild(link);
          link.click();
          document.body.removeChild(link);
          URL.revokeObjectURL(url);

          toastSuccess(
            res.truncated ? t("Exportação parcial") : t("Exportação concluída"),
            res.truncated
              ? t("Arquivo {{v0}} contém os primeiros 1000 registros. Use paginação para exportar por partes.", { v0: filename })
              : t("Arquivo {{v0}} contendo {{v1}} registros baixado com sucesso!", { v0: filename, v1: res.rows.length }),
          );
        }
      } catch (err: unknown) {
        const msg = getApiErrorMessage(err, t("Erro ao carregar dados para exportação."));
        toastError(t("Erro ao exportar tudo"), msg);
      }
    },
    [id, query, executeQuery, canReadData, toastSuccess, toastError, selectedTable, lastExecutedQuery, parsePagination, isMongo]
  );

  const handleSaveTableChanges = useCallback(
    async (
      changes: Array<{
        key: Record<string, unknown>;
        changes: Record<string, unknown>;
      }>,
      ) => {
      if (!canWriteData || !id || !selectedTable) return;
      if (changes.length > 1) {
        toastError(
          isMongo ? t("Salve um documento por vez") : t("Salve uma linha por vez"),
          isMongo ? t("Cada documento é confirmado e auditado em uma operação separada.") : t("Cada linha é confirmada e auditada em uma transação separada."),
        );
        return;
      }
      for (const change of changes) {
        await updateTableRow.mutateAsync({
          id,
          schema: selectedTable.schema,
          table: selectedTable.name,
          key: change.key,
          changes: change.changes,
        });
      }
      toastSuccess(
        t("Alterações salvas"),
        isMongo ? t("Os dados da coleção foram atualizados.") : t("Os dados da tabela foram atualizados."),
      );
      executeRaw(query);
    },
    [canWriteData, id, selectedTable, updateTableRow, toastSuccess, toastError, executeRaw, query, isMongo],
  );

  const handleInsertRow = useCallback(async () => {
    if (!canWriteData || !id || !selectedTable) return;
    const confirmed = await rowConfirm({
      title: isMongo ? t("Criar documento padrão") : t("Criar linha padrão"),
      description: isMongo ? t("Inserir um documento usando os valores padrão da coleção?") : t("Inserir uma linha usando os valores padrão da tabela?"),
      variant: "warning",
    });
    if (!confirmed) return;
    await insertTableRow.mutateAsync({
      id,
      schema: selectedTable.schema,
      table: selectedTable.name,
      values: {},
    });
    toastSuccess(
      isMongo ? t("Documento criado") : t("Linha criada"),
      isMongo ? t("Um novo documento foi inserido com valores padrão.") : t("Uma nova linha foi inserida com valores padrão."),
    );
    executeRaw(query);
  }, [canWriteData, id, selectedTable, insertTableRow, toastSuccess, executeRaw, query, rowConfirm, isMongo]);

  const handleDeleteRow = useCallback(
    async (key: Record<string, unknown>) => {
      if (!canWriteData || !id || !selectedTable) return;
      const confirmed = await rowConfirm({
        title: isMongo ? t("Excluir documento") : t("Excluir linha"),
        description: isMongo
          ? t("Tem certeza que deseja excluir o documento selecionado? Esta ação não pode ser desfeita.")
          : t("Tem certeza que deseja excluir a linha selecionada? Esta ação não pode ser desfeita."),
        variant: "danger",
      });
      if (!confirmed) return;
      await deleteTableRow.mutateAsync({
        id,
        schema: selectedTable.schema,
        table: selectedTable.name,
        key,
      });
      toastSuccess(
        isMongo ? t("Documento excluído") : t("Linha excluída"),
        isMongo ? t("O documento selecionado foi removido.") : t("A linha selecionada foi removida."),
      );
      executeRaw(query);
    },
    [canWriteData, id, selectedTable, deleteTableRow, toastSuccess, executeRaw, query, rowConfirm, isMongo],
  );

  const tableMutationError =
    updateTableRow.error ||
    insertTableRow.error ||
    deleteTableRow.error;

  useEffect(() => {
    if (!tableMutationError) return;
    toastError(
      t("Erro ao alterar dados"),
      getApiErrorMessage(
        tableMutationError,
        t("Não foi possível salvar a alteração."),
      ),
    );
  }, [tableMutationError, toastError]);

  // Keyboard shortcuts
  useEffect(() => {
    const handleKeyDown = (e: KeyboardEvent) => {
      if (e.ctrlKey && e.key === "Enter") {
        e.preventDefault();
        handleRunQuery();
      }
      if (supportsExplain && e.ctrlKey && e.shiftKey && e.key === "E") {
        e.preventDefault();
        handleExplain();
      }
    };
    window.addEventListener("keydown", handleKeyDown);
    return () => window.removeEventListener("keydown", handleKeyDown);
  }, [handleRunQuery, handleExplain, supportsExplain]);

  if (isMeLoading || (me?.user?.id && isAccessLoading)) {
    return (
      <div className="flex h-64 items-center justify-center text-sm text-slate-500">{t("Verificando acesso aos dados...")}</div>
    );
  }

  if (!canReadData) {
    return (
      <div className="flex h-64 flex-col items-center justify-center gap-3 text-center text-red-200">
        <AlertTriangle className="h-7 w-7 text-red-300" />
        <p className="text-sm">{t("Seu usuário não possui grant data:read para este banco.")}</p>
      </div>
    );
  }

  return (
    <>
      {rowConfirmDialog}
      <div
        className={
          fullscreen
            ? "-m-4 flex h-[calc(100vh-4rem)] flex-col overflow-hidden bg-slate-950 sm:-m-6 lg:-m-8"
            : "flex h-[calc(100vh-12rem)] overflow-hidden rounded-2xl border border-white/10 bg-slate-900/70"
        }
      >
        {fullscreen && (
          <div className="flex flex-wrap items-center gap-3 border-b border-white/10 bg-slate-950/95 px-4 py-3 sm:px-6">
            {backTo && (
              <Link
                to={backTo}
                className="inline-flex h-9 w-9 items-center justify-center rounded-lg border border-white/10 text-slate-400 transition-colors hover:bg-white/5 hover:text-slate-100"
                aria-label={t("Voltar para detalhes do banco")}
              >
                <ArrowLeft className="h-4 w-4" />
              </Link>
            )}
            <div className="min-w-0">
              <p className="text-xs font-semibold uppercase tracking-[0.24em] text-primary-400">{isMongo ? t("Coleções") : t("Tabelas")}</p>
              <h1 className="truncate text-lg font-semibold text-slate-100">
                {databaseName || t("Explorar dados")}
              </h1>
            </div>
            <div className="ml-auto flex items-center gap-2">
              {supportsSchemaBrowser && (
                <Button
                  variant="ghost"
                  size="sm"
                  onClick={() => setShowSchemaBrowser((value) => !value)}
                  className="gap-1.5 text-xs"
                >
                  {showSchemaBrowser ? (
                    <PanelLeftClose className="h-3.5 w-3.5" />
                  ) : (
                    <PanelLeftOpen className="h-3.5 w-3.5" />
                  )}
                  {showSchemaBrowser ? (isMongo ? t("Ocultar coleções") : t("Ocultar tabelas")) : (isMongo ? t("Mostrar coleções") : t("Mostrar tabelas"))}
                </Button>
              )}
              <Button
                variant="secondary"
                size="sm"
                onClick={() => setShowEditor((value) => !value)}
                className="gap-1.5 text-xs"
              >
                <Code2 className="h-3.5 w-3.5" />
                {isMongo ? "MQL" : "SQL"}
              </Button>
            </div>
          </div>
        )}

        <div className="flex min-h-0 flex-1 overflow-hidden">
          {/* History Panel (conditionally shown) */}
          {showHistory && (
            <div className="w-72 flex-shrink-0">
              <QueryHistory
                history={history}
                onSelect={(q) => {
                  setQuery(q);
                  setShowHistory(false);
                }}
                onClose={() => setShowHistory(false)}
                isMongo={isMongo}
              />
            </div>
          )}

          {/* Schema Browser */}
          {supportsSchemaBrowser && showSchemaBrowser && (
            <div
              className={
                fullscreen
                  ? "w-72 flex-shrink-0 max-md:absolute max-md:inset-y-0 max-md:left-0 max-md:z-20 max-md:shadow-2xl max-md:shadow-black/50"
                  : "w-64 flex-shrink-0"
              }
            >
              <SchemaBrowser
                schema={schema || []}
                onSelectTable={handleSelectTable}
                selectedTableKey={selectedTableKey}
                isQueryLoading={executeQuery.isPending}
                isMongo={isMongo}
              />
            </div>
          )}

          {/* Main Content */}
          <div className="flex-1 flex flex-col min-w-0">
            {/* SQL Editor */}
            {showEditor && (
              <div
                style={{
                  height: fullscreen
                    ? Math.min(editorHeight, 220)
                    : editorHeight,
                }}
                className="flex-shrink-0 border-b border-white/10 relative"
              >
                {!supportsSqlClient && (
                  <div className="flex items-center gap-2 border-b border-amber-400/20 bg-amber-500/10 px-4 py-2 text-xs font-medium text-amber-100">
                    <AlertTriangle className="h-4 w-4 text-amber-300" />{isMongo ? t("Execução de consultas desativada pela capability desta engine.") : t("Execução SQL desativada pela capability desta engine.")}</div>
                )}
                <SqlEditor
                  value={query}
                  schema={schema ?? []}
                  onChange={setQuery}
                  onRun={handleRunQuery}
                  onExplain={supportsExplain ? handleExplain : undefined}
                  onCancel={handleCancel}
                  isLoading={executeQuery.isPending}
                  isWriteMode={false}
                  isMongo={isMongo}
                  isCql={isCql}
                />
                {/* Resize Handle */}
                <div
                  className="absolute -bottom-1 left-0 right-0 h-2 cursor-ns-resize z-20 hover:bg-primary-500/20 transition-colors"
                  onMouseDown={(e: React.MouseEvent) => {
                    const startY = e.clientY;
                    const startH = editorHeight;
                    const move = (me: MouseEvent) =>
                      setEditorHeight(
                        Math.max(120, startH + me.clientY - startY),
                      );
                    const up = () => {
                      window.removeEventListener("mousemove", move);
                      window.removeEventListener("mouseup", up);
                    };
                    window.addEventListener("mousemove", move);
                    window.addEventListener("mouseup", up);
                  }}
                />
              </div>
            )}

            {/* Results Section */}
            <div className="flex-1 flex flex-col min-h-0">
              <div className="flex items-center border-b border-white/10 bg-black/20 px-4" role="tablist">
                <button
                  role="tab"
                  aria-selected={activeTab === "data"}
                  onClick={() => setActiveTab("data")}
                  className={`flex items-center gap-2 px-4 py-3 text-xs font-bold uppercase tracking-widest transition-colors border-b-2 ${
                    activeTab === "data"
                      ? "border-primary-500 text-primary-400"
                      : "border-transparent text-slate-500 hover:text-slate-300"
                  }`}
                >
                  <TableIcon className="h-3 w-3" />{t("Resultados")}</button>
                <div className="ml-auto">
                  <Button
                    variant="ghost"
                    size="sm"
                    onClick={() => setShowHistory((h) => !h)}
                    className={`gap-1.5 text-xs ${showHistory ? "text-primary-400" : "text-slate-500"}`}
                  >
                    <History className="h-3.5 w-3.5" />{t("Histórico")}</Button>
                </div>
              </div>

              <div className="flex-1 min-h-0">
                <DataGrid
                  result={result}
                  isLoading={executeQuery.isPending && !isFetchingMore}
                  error={error}
                  isExplain={isExplain}
                  onRetry={query.trim() ? handleRetry : undefined}
                  selectedTable={selectedTable}
                  onSaveChanges={canWriteData ? handleSaveTableChanges : undefined}
                  onInsertRow={canWriteData ? handleInsertRow : undefined}
                  onDeleteRow={canWriteData ? handleDeleteRow : undefined}
                  onRefresh={query.trim() ? handleRetry : undefined}
                  onConfirmSaveChanges={(count) => rowConfirm({
                    title: t("Salvar alterações"),
                    description: isMongo
                      ? t("Salvar {{v0}} alteração{{v1}} nos documentos da coleção?", { v0: count, v1: count === 1 ? "" : "es" })
                      : t("Salvar {{v0}} alteração{{v1}} nos dados da tabela?", { v0: count, v1: count === 1 ? "" : "es" }),
                    variant: "warning",
                  })}
                  isMutationLoading={
                    updateTableRow.isPending ||
                    insertTableRow.isPending ||
                    deleteTableRow.isPending
                  }
                  onFetchMore={fetchMoreRows}
                  isFetchingMore={isFetchingMore}
                  hasMoreRows={hasMoreRows}
                  onExportAllRows={handleExportAllRows}
                  engine={engine}
                />
              </div>
            </div>
          </div>
        </div>
      </div>
    </>
  );
}
