import { t, locale } from '../lib/i18n';
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import CodeMirror from "@uiw/react-codemirror";
import { acceptCompletion } from "@codemirror/autocomplete";
import { PostgreSQL, sql, type SQLNamespace } from "@codemirror/lang-sql";
import { Prec } from "@codemirror/state";
import { oneDark } from "@codemirror/theme-one-dark";
import { keymap } from "@codemirror/view";
import type { DatabaseSchemaTable, QueryResult } from "../hooks/useSqlClient";
import {
  Search,
  Table as TableIcon,
  Columns,
  ChevronRight,
  ChevronDown,
  ChevronUp,
  ChevronsUpDown,
  Database,
  Play,
  Square,
  Zap,
  ShieldAlert,
  ShieldCheck,
  History,
  X,
  RotateCw,
  Download,
  FolderTree,
  KeyRound,
  Save,
  Undo2,
  Plus,
  Copy,
  Trash2,
} from "lucide-react";
import { Button } from "./ui/Button";
import { cn, copyToClipboard } from "../lib/utils";
import { useToast } from "../contexts/ToastContext";

// ─── Schema Browser ──────────────────────────────────────────────────────────

interface SchemaBrowserProps {
  schema: DatabaseSchemaTable[];
  onSelectTable: (table: DatabaseSchemaTable) => void;
  selectedTableKey?: string | null;
  isQueryLoading?: boolean;
  isMongo?: boolean;
}

export function SchemaBrowser({
  schema,
  onSelectTable,
  selectedTableKey,
  isQueryLoading = false,
  isMongo = false,
}: SchemaBrowserProps) {
  const [searchTerm, setSearchTerm] = useState<string>("");
  const [expandedTables, setExpandedTables] = useState<Record<string, boolean>>(
    {},
  );
  const [expandedSchemas, setExpandedSchemas] = useState<
    Record<string, boolean>
  >({ public: true });

  const toggleTable = (tableKey: string) => {
    setExpandedTables((prev) => ({ ...prev, [tableKey]: !prev[tableKey] }));
  };

  const filteredSchema = schema.filter(
    (t) =>
      t.schema.toLowerCase().includes(searchTerm.toLowerCase()) ||
      t.name.toLowerCase().includes(searchTerm.toLowerCase()) ||
      t.columns.some((c) =>
        c.name.toLowerCase().includes(searchTerm.toLowerCase()),
      ),
  );

  const schemas = filteredSchema.reduce<Record<string, DatabaseSchemaTable[]>>(
    (acc, table) => {
      acc[table.schema] = [...(acc[table.schema] || []), table];
      return acc;
    },
    {},
  );

  return (
    <div className="flex flex-col h-full border-r border-white/10 bg-black/20 overflow-hidden">
      <div className="space-y-3 p-4 border-b border-white/10">
        <div>
          <p className="text-xs font-semibold uppercase tracking-[0.24em] text-primary-400">{isMongo ? t("Coleções") : t("Tabelas")}</p>
          <p className="mt-1 text-xs text-slate-500">{isMongo ? t("Escolha o database e clique na coleção para abrir os documentos.") : t("Escolha um schema e clique na tabela para abrir os dados.")}</p>
        </div>
        <div className="relative">
          <Search className="absolute left-3 top-1/2 -translate-y-1/2 h-4 w-4 text-slate-500" />
          <input
            type="text"
            placeholder={isMongo ? t("Filtrar databases, coleções ou campos...") : t("Filtrar schemas, tabelas ou colunas...")}
            className="w-full bg-white/5 border border-white/10 rounded-lg py-2 pl-10 pr-4 text-sm focus:outline-none focus:ring-1 focus:ring-primary-500/50"
            value={searchTerm}
            onChange={(e) => setSearchTerm(e.target.value)}
          />
        </div>
      </div>

      <div className="flex-1 overflow-y-auto p-2 space-y-1 custom-scrollbar">
        {filteredSchema.length === 0 && (
          <div className="px-3 py-8 text-center text-xs text-slate-500">{isMongo ? t("Nenhuma coleção encontrada.") : t("Nenhuma tabela encontrada.")}</div>
        )}
        {Object.entries(schemas).map(([schemaName, tables]) => {
          const schemaExpanded = expandedSchemas[schemaName] ?? true;
          return (
            <div key={schemaName} className="space-y-1">
              <div className="flex items-center gap-2 rounded-lg px-2 py-1.5 text-slate-300 hover:bg-white/5">
                <button
                  type="button"
                  aria-label={
                    schemaExpanded
                      ? t("Recolher schema {{v0}}", { v0: schemaName })
                      : t("Expandir schema {{v0}}", { v0: schemaName })
                  }
                  aria-expanded={schemaExpanded}
                  onClick={() =>
                    setExpandedSchemas((prev) => ({
                      ...prev,
                      [schemaName]: !schemaExpanded,
                    }))
                  }
                  className="flex h-7 w-7 shrink-0 items-center justify-center rounded-md text-slate-500 transition-colors hover:bg-white/10 hover:text-slate-200"
                >
                  {schemaExpanded ? (
                    <ChevronDown className="h-4 w-4" />
                  ) : (
                    <ChevronRight className="h-4 w-4" />
                  )}
                </button>
                <FolderTree className="h-4 w-4 shrink-0 text-amber-400" />
                <span className="min-w-0 flex-1 truncate text-sm font-semibold">
                  {schemaName}
                </span>
                <span className="font-mono text-[10px] text-slate-500">
                  {tables.length}
                </span>
              </div>

              {schemaExpanded && (
                <div className="ml-3 space-y-1 border-l border-white/5 pl-2">
                  {tables.map((table) => {
                    const tableKey = `${table.schema}.${table.name}`;
                    const isSelected = selectedTableKey === tableKey;
                    return (
                      <div key={tableKey} className="space-y-1">
                        <div
                          className={cn(
                            "w-full flex items-center gap-2 rounded-lg px-2 py-1.5 text-left transition-colors group",
                            isSelected
                              ? "bg-primary-500/15 text-primary-100 ring-1 ring-primary-500/25"
                              : "hover:bg-white/5",
                          )}
                        >
                          <button
                            type="button"
                            aria-label={
                              expandedTables[tableKey]
                                ? t("Recolher colunas de {{v0}}", { v0: table.name })
                                : t("Expandir colunas de {{v0}}", { v0: table.name })
                            }
                            aria-expanded={!!expandedTables[tableKey]}
                            onClick={() => toggleTable(tableKey)}
                            className="flex h-7 w-7 shrink-0 items-center justify-center rounded-md text-slate-500 transition-colors hover:bg-white/10 hover:text-slate-200"
                          >
                            {expandedTables[tableKey] ? (
                              <ChevronDown className="h-4 w-4" />
                            ) : (
                              <ChevronRight className="h-4 w-4" />
                            )}
                          </button>
                          <button
                            type="button"
                            onClick={() => onSelectTable(table)}
                            disabled={isQueryLoading && isSelected}
                            className="flex min-w-0 flex-1 items-center gap-2 rounded-md py-1 pr-1 text-left disabled:cursor-wait"
                          >
                            <TableIcon className="h-4 w-4 shrink-0 text-primary-400" />
                            <span className="truncate text-sm font-medium text-slate-200">
                              {table.name}
                            </span>
                            {isQueryLoading && isSelected && (
                              <RotateCw className="ml-auto h-3.5 w-3.5 shrink-0 animate-spin text-primary-300" />
                            )}
                          </button>
                        </div>

                        {expandedTables[tableKey] && (
                          <div className="ml-6 space-y-1 border-l border-white/5 pl-2">
                            {table.columns.map((col) => (
                              <div
                                key={col.name}
                                className="flex items-center gap-2 px-2 py-1 text-xs text-slate-400"
                              >
                                {col.isPrimaryKey ? (
                                  <KeyRound className="h-3 w-3 text-amber-400" />
                                ) : (
                                  <Columns className="h-3 w-3 text-slate-600" />
                                )}
                                <span
                                  className={
                                    col.isPrimaryKey ? "text-amber-400/90" : ""
                                  }
                                >
                                  {col.name}
                                </span>
                                <span className="text-[10px] opacity-50 uppercase">
                                  {col.type}
                                </span>
                              </div>
                            ))}
                          </div>
                        )}
                      </div>
                    );
                  })}
                </div>
              )}
            </div>
          );
        })}
      </div>
    </div>
  );
}

// ─── Sql Editor ──────────────────────────────────────────────────────────────

interface SqlEditorProps {
  value: string;
  schema: DatabaseSchemaTable[];
  onChange: (value: string) => void;
  onRun: () => void;
  onExplain?: () => void;
  onCancel: () => void;
  isLoading: boolean;
  isWriteMode: boolean;
  isMongo?: boolean;
  isCql?: boolean;
}

function findQueryTable(value: string, schema: DatabaseSchemaTable[]) {
  const match =
    /\b(?:FROM|JOIN)\s+(?:"((?:[^"]|"")+)"|([A-Za-z_][\w$]*))(?:\s*\.\s*(?:"((?:[^"]|"")+)"|([A-Za-z_][\w$]*)))?/i.exec(
      value,
    );
  if (!match) return undefined;

  const first = (match[1] ?? match[2]).replace(/""/g, '"');
  const second = match[3] ?? match[4];
  const tableName = (second ?? first).replace(/""/g, '"');

  return schema.find(
    (table) =>
      table.name === tableName &&
      (!second || table.schema === first),
  );
}

export function SqlEditor({
  value,
  schema,
  onChange,
  onRun,
  onExplain,
  onCancel,
  isLoading,
  isWriteMode,
  isMongo = false,
  isCql = false,
}: SqlEditorProps) {
  const completionSchema = useMemo<SQLNamespace>(() => {
    const schemas: Record<
      string,
      Record<
        string,
        Array<{ label: string; type: string; detail: string }>
      >
    > = {};

    for (const table of schema) {
      const tables = (schemas[table.schema] ??= {});
      tables[table.name] = table.columns.map((column) => ({
        label: column.name,
        apply: `"${column.name.replace(/"/g, '""')}"`,
        type: "property",
        detail: column.type,
      }));
    }

    return schemas;
  }, [schema]);

  const queryTable = useMemo(() => findQueryTable(value, schema), [schema, value]);
  const defaultSchema =
    queryTable?.schema ??
    (schema.some((table) => table.schema === "public")
      ? "public"
      : schema[0]?.schema);

  const sqlExtension = useMemo(
    () =>
      sql({
        dialect: PostgreSQL,
        schema: completionSchema,
        defaultSchema,
        defaultTable: queryTable?.name,
        upperCaseKeywords: true,
      }),
    [completionSchema, defaultSchema, queryTable],
  );

  return (
    <div className="flex flex-col h-full bg-[#282c34]">
      {/* Mode badge */}
      <div className="flex items-center gap-2 px-4 py-1.5 border-b border-white/5 bg-black/20">
        {isWriteMode ? (
          <span className="flex items-center gap-1.5 text-xs font-semibold text-amber-400 uppercase tracking-wider">
            <ShieldAlert className="h-3.5 w-3.5" />{t("Write Mode — Cuidado com queries destrutivas")}</span>
        ) : (
          <span className="flex items-center gap-1.5 text-xs font-semibold text-primary-400 uppercase tracking-wider">
            <ShieldCheck className="h-3.5 w-3.5" />{t("Read-Only")}</span>
        )}
      </div>

      {/* CodeMirror editor */}
      <div className="flex-1 overflow-auto custom-scrollbar">
        <CodeMirror
          value={value}
          onChange={onChange}
          extensions={[
            sqlExtension,
            Prec.highest(
              keymap.of([{ key: "Tab", run: acceptCompletion }]),
            ),
          ]}
          theme={oneDark}
          placeholder={isMongo ? t("// Escreva sua consulta MongoDB aqui (ex: db.collection.find())...") : isCql ? t("-- Escreva sua consulta CQL somente leitura (ex: SELECT * FROM tabela WHERE chave = 'x' LIMIT 100)...") : t("-- Escreva sua consulta SQL aqui...")}
          basicSetup={{
            lineNumbers: true,
            highlightActiveLineGutter: true,
            highlightSpecialChars: true,
            foldGutter: false,
            dropCursor: true,
            allowMultipleSelections: true,
            indentOnInput: true,
            bracketMatching: true,
            closeBrackets: true,
            autocompletion: true,
            rectangularSelection: true,
            crosshairCursor: false,
            highlightActiveLine: true,
            highlightSelectionMatches: true,
            closeBracketsKeymap: true,
            searchKeymap: false,
          }}
          style={{ height: "100%", fontSize: "13px" }}
        />
      </div>

      {/* Toolbar */}
      <div className="p-3 border-t border-white/10 flex justify-between items-center bg-black/40">
        <div className="text-xs text-slate-500">
          <kbd className="px-1.5 py-0.5 rounded bg-white/5 border border-white/10">
            Ctrl+Enter
          </kbd>{" "}{t("Executar")}
          {onExplain && (
            <>
              {" · "}
              <kbd className="px-1.5 py-0.5 rounded bg-white/5 border border-white/10">
                Ctrl+Shift+E
              </kbd>{" "}
              EXPLAIN
            </>
          )}
          {" · "}
          <kbd className="px-1.5 py-0.5 rounded bg-white/5 border border-white/10">
            Tab
          </kbd>{" "}{t("Completar")}</div>
        <div className="flex items-center gap-2">
          {isLoading ? (
            <Button
              variant="danger"
              size="sm"
              onClick={onCancel}
              className="gap-1.5"
            >
              <Square className="h-3 w-3" />{t("Cancelar")}</Button>
          ) : (
            <>
              {onExplain && (
                <Button
                  variant="secondary"
                  size="sm"
                  onClick={onExplain}
                  disabled={!value.trim()}
                  className="gap-1.5"
                >
                  <Zap className="h-3.5 w-3.5" />
                  EXPLAIN
                </Button>
              )}
              <Button
                variant="primary"
                size="sm"
                onClick={onRun}
                disabled={!value.trim()}
                className="gap-1.5"
              >
                <Play className="h-3.5 w-3.5" />{t("Executar")}</Button>
            </>
          )}
        </div>
      </div>
    </div>
  );
}

// ─── Query History Panel ──────────────────────────────────────────────────────

export interface QueryHistoryEntry {
  id: string;
  query: string;
  executedAt: Date;
  rowCount?: number;
  success: boolean;
}

interface QueryHistoryProps {
  history: QueryHistoryEntry[];
  onSelect: (query: string) => void;
  onClose: () => void;
  isMongo?: boolean;
}

export function QueryHistory({
  history,
  onSelect,
  onClose,
  isMongo = false,
}: QueryHistoryProps) {
  return (
    <div className="flex flex-col h-full border-r border-white/10 bg-zinc-900/80 overflow-hidden">
      <div className="flex items-center justify-between px-4 py-3 border-b border-white/10">
        <span className="flex items-center gap-2 text-sm font-semibold text-slate-200">
          <History className="h-4 w-4 text-primary-400" />{t("Histórico")}</span>
        <button
          onClick={onClose}
          className="text-slate-500 hover:text-slate-300 transition-colors"
        >
          <X className="h-4 w-4" />
        </button>
      </div>
      <div className="flex-1 overflow-y-auto custom-scrollbar p-2 space-y-1">
        {history.length === 0 && (
          <p className="text-center text-xs text-slate-500 mt-8">{isMongo ? t("Nenhuma consulta executada ainda.") : t("Nenhuma query executada ainda.")}</p>
        )}
        {history.map((entry) => (
          <button
            key={entry.id}
            onClick={() => onSelect(entry.query)}
            className={cn(
              "w-full text-left rounded-lg px-3 py-2.5 border transition-colors hover:bg-white/5 space-y-1",
              entry.success
                ? "border-white/5"
                : "border-red-500/20 bg-red-500/5",
            )}
          >
            <p className="text-xs font-mono text-slate-300 truncate">
              {entry.query}
            </p>
            <div className="flex items-center gap-2 text-[10px] text-slate-500">
              <span>{entry.executedAt.toLocaleTimeString(locale)}</span>
              {entry.rowCount !== undefined && (
                <span>{entry.rowCount} {isMongo ? t("documentos") : t("linhas")}</span>
              )}
              {!entry.success && <span className="text-red-400">{t("Erro")}</span>}
            </div>
          </button>
        ))}
      </div>
    </div>
  );
}

// ─── Data Grid ───────────────────────────────────────────────────────────────

interface DataGridProps {
  result: QueryResult | null;
  isLoading: boolean;
  error: string | null;
  isExplain?: boolean;
  onRetry?: () => void;
  selectedTable?: DatabaseSchemaTable | null;
  onSaveChanges?: (
    changes: Array<{
      key: Record<string, unknown>;
      changes: Record<string, unknown>;
    }>,
  ) => Promise<void>;
  onBatchInsertRows?: (rows: Record<string, unknown>[]) => Promise<void>;
  onInsertRow?: () => Promise<void>;
  onDeleteRow?: (key: Record<string, unknown>) => Promise<void>;
  onDuplicateRow?: (key: Record<string, unknown>) => Promise<void>;
  onRefresh?: () => void;
  onConfirmSaveChanges?: (count: number) => Promise<boolean>;
  isMutationLoading?: boolean;
  onFetchMore?: () => void;
  isFetchingMore?: boolean;
  hasMoreRows?: boolean;
  onExportAllRows?: (format: "csv" | "json" | "markdown") => Promise<void>;
  engine?: string | number;
}

export function getEngineLabel(engine?: string | number): string {
  if (engine === undefined || engine === null) return "SQL";
  const e = String(engine).toLowerCase();
  if (e === "0" || e === "postgresql" || e === "postgres") return "PostgreSQL";
  if (e === "1" || e === "mongodb" || e === "mongo") return "MongoDB";
  if (e === "2" || e === "mysql") return "MySQL";
  if (e === "3" || e === "mariadb") return "MariaDB";
  if (e === "5" || e === "cassandra") return "Apache Cassandra (CQL)";
  return String(engine);
}

export function DataGrid({
  result,
  isLoading,
  error,
  isExplain,
  onRetry,
  selectedTable,
  onSaveChanges,
  onBatchInsertRows,
  onInsertRow,
  onDeleteRow,
  onDuplicateRow,
  onRefresh,
  onConfirmSaveChanges,
  isMutationLoading = false,
  onFetchMore,
  isFetchingMore = false,
  hasMoreRows = false,
  onExportAllRows,
  engine,
}: DataGridProps) {
  const isMongo =
    String(engine).toLowerCase() === "1" ||
    String(engine).toLowerCase() === "mongodb" ||
    String(engine).toLowerCase() === "mongo";
  const [editingCell, setEditingCell] = useState<{
    rowIndex: number;
    field: string;
  } | null>(null);
  const [draftValue, setDraftValue] = useState("");
  const [changes, setChanges] = useState<
    Record<string, Record<string, unknown>>
  >({});
  const [selectedCell, setSelectedCell] = useState<{
    rowIndex: number;
    field: string;
  } | null>(null);
  const [selectionAnchor, setSelectionAnchor] = useState<{
    rowIndex: number;
    field: string;
  } | null>(null);
  const [selectionEnd, setSelectionEnd] = useState<{
    rowIndex: number;
    field: string;
  } | null>(null);
  const [appendedRowCount, setAppendedRowCount] = useState(0);

  // Estados de ordenação e ferramentas locais
  const [sortColumn, setSortColumn] = useState<string | null>(null);
  const [sortDirection, setSortDirection] = useState<"asc" | "desc" | null>(null);
  const [localSearchTerm, setLocalSearchTerm] = useState("");
  const [showExportDropdown, setShowExportDropdown] = useState(false);
  const [showRecordDetails, setShowRecordDetails] = useState(false);
  const [isExportingAll, setIsExportingAll] = useState(false);

  const { success: toastSuccess } = useToast();

  const tableRef = useRef<HTMLDivElement>(null);
  const dragStateRef = useRef<{
    active: boolean;
    start: { rowIndex: number; field: string } | null;
    end: { rowIndex: number; field: string } | null;
  }>({ active: false, start: null, end: null });

  const focusTable = useCallback(() => {
    tableRef.current?.focus();
  }, []);

  const undoStackRef = useRef<Record<string, Record<string, unknown>>[]>([]);
  const changesRef = useRef<Record<string, Record<string, unknown>>>({});

  const updateChangesWithUndo = useCallback(
    (
      updater: (
        prev: Record<string, Record<string, unknown>>,
      ) => Record<string, Record<string, unknown>>,
    ) => {
      setChanges((prev) => {
        undoStackRef.current = [
          ...undoStackRef.current,
          structuredClone(prev),
        ];
        const next = updater(prev);
        changesRef.current = next;
        return next;
      });
    },
    [],
  );

  const clearChangesWithUndo = useCallback(
    (value: Record<string, Record<string, unknown>>) => {
      undoStackRef.current = [];
      changesRef.current = value;
      setChanges(value);
    },
    [],
  );

  const applyUndo = useCallback(() => {
    if (undoStackRef.current.length === 0) return;
    const stack = [...undoStackRef.current];
    const prev = stack.pop()!;
    undoStackRef.current = stack;
    changesRef.current = prev;
    setChanges(prev);
  }, []);

  useEffect(() => {
    changesRef.current = changes;
  }, [changes]);

  // Resetar estados locais ao carregar novas queries/tabelas
  useEffect(() => {
    clearChangesWithUndo({});
    setEditingCell(null);
    setSelectedCell(null);
    setSelectionAnchor(null);
    setSelectionEnd(null);
    setAppendedRowCount(0);
    setSortColumn(null);
    setSortDirection(null);
    setLocalSearchTerm("");
    setShowExportDropdown(false);
    setShowRecordDetails(false);
    dragStateRef.current = { active: false, start: null, end: null };
  }, [result, selectedTable, clearChangesWithUndo]);

  useEffect(() => {
    const handleMouseUp = () => {
      if (dragStateRef.current.active) {
        dragStateRef.current.active = false;
        const { start, end } = dragStateRef.current;
        if (
          start &&
          end &&
          start.rowIndex === end.rowIndex &&
          start.field === end.field
        ) {
          setSelectionAnchor(null);
          setSelectionEnd(null);
          setSelectedCell({
            rowIndex: start.rowIndex,
            field: start.field,
          });
        }
        dragStateRef.current.start = null;
        dragStateRef.current.end = null;
      }
    };
    document.addEventListener("mouseup", handleMouseUp);
    return () => document.removeEventListener("mouseup", handleMouseUp);
  }, []);

  const primaryKeyColumns =
    selectedTable?.columns
      .filter((column) => column.isPrimaryKey)
      .map((column) => column.name) ?? [];
  const canEdit = Boolean(
    selectedTable &&
    !isExplain &&
    primaryKeyColumns.length > 0 &&
    onSaveChanges,
  );
  const canInsert = Boolean(selectedTable && !isExplain && onInsertRow);
  const pendingChangeCount = Object.values(changes).reduce(
    (total, rowChanges) => total + Object.keys(rowChanges).length,
    0,
  );

  const totalRows = (result?.rows.length ?? 0) + appendedRowCount;
  const fields = useMemo(() => result?.fields ?? [], [result]);

  // Ordenação client-side
  const sortedRows = useMemo(() => {
    if (!result) return [];

    const rowsWithIdx = result.rows.map((row, index) => ({
      row,
      originalIndex: index,
    }));

    if (sortColumn && sortDirection) {
      rowsWithIdx.sort((a, b) => {
        const valA = a.row[sortColumn];
        const valB = b.row[sortColumn];

        if (valA === valB) return 0;
        if (valA === null || valA === undefined) return 1;
        if (valB === null || valB === undefined) return -1;

        const comparison =
          typeof valA === "number" && typeof valB === "number"
            ? valA - valB
            : isDate(valA) && isDate(valB)
              ? new Date(valA as string | number | Date).getTime() -
                new Date(valB as string | number | Date).getTime()
              : String(valA).localeCompare(String(valB), undefined, {
                  numeric: true,
                  sensitivity: "base",
                });

        return sortDirection === "asc" ? comparison : -comparison;
      });
    }

    return rowsWithIdx;
  }, [result, sortColumn, sortDirection]);

  // Estrutura allRows combinando ordenados e novas linhas
  const allRows = useMemo(() => {
    const existing = sortedRows;
    const appended = Array.from({ length: appendedRowCount }, (_, i) => ({
      row: {} as Record<string, unknown>,
      originalIndex: (result?.rows.length ?? 0) + i,
    }));
    return [...existing, ...appended];
  }, [sortedRows, appendedRowCount, result]);

  const handleSort = (columnName: string) => {
    if (sortColumn === columnName) {
      if (sortDirection === "asc") {
        setSortDirection("desc");
      } else if (sortDirection === "desc") {
        setSortColumn(null);
        setSortDirection(null);
      } else {
        setSortDirection("asc");
      }
    } else {
      setSortColumn(columnName);
      setSortDirection("asc");
    }
  };

  const handleScroll = (e: React.UIEvent<HTMLDivElement>) => {
    const target = e.currentTarget;
    const isAtBottom = target.scrollHeight - target.scrollTop <= target.clientHeight + 120;

    if (isAtBottom && onFetchMore && !isLoading && !isFetchingMore && hasMoreRows) {
      onFetchMore();
    }
  };

  const getRowKey = (row: Record<string, unknown>) => {
    return primaryKeyColumns.reduce<Record<string, unknown>>((acc, column) => {
      acc[column] = row[column];
      return acc;
    }, {});
  };

  const getCellValue = useCallback(
    (rowIndex: number, field: string) => {
      const rowChange = changes[String(rowIndex)];
      if (rowChange && Object.prototype.hasOwnProperty.call(rowChange, field)) {
        return rowChange[field];
      }
      return result?.rows[rowIndex]?.[field];
    },
    [changes, result],
  );

  const commitCell = () => {
    if (!editingCell) return;
    const rowKey = String(editingCell.rowIndex);
    const nextValue = parseEditableValue(draftValue);
    const originalValue =
      result?.rows[editingCell.rowIndex]?.[editingCell.field];

    updateChangesWithUndo((prev) => {
      const next = { ...prev, [rowKey]: { ...(prev[rowKey] || {}) } };
      if (valuesEqual(originalValue, nextValue)) {
        delete next[rowKey][editingCell.field];
      } else {
        next[rowKey][editingCell.field] = nextValue;
      }
      if (Object.keys(next[rowKey]).length === 0) delete next[rowKey];
      return next;
    });
    setEditingCell(null);
    setTimeout(() => focusTable(), 0);
  };

  const startEditing = useCallback(
    (rowIndex: number, field: string) => {
      if (!canEdit || isMutationLoading) return;
      setSelectedCell({ rowIndex, field });
      setEditingCell({ rowIndex, field });
      setDraftValue(toEditableValue(getCellValue(rowIndex, field)));
    },
    [canEdit, isMutationLoading, getCellValue],
  );

  // Filtro local em tempo real
  const filteredRows = useMemo(() => {
    if (!localSearchTerm.trim()) return allRows;

    const term = localSearchTerm.toLowerCase().trim();
    return allRows.filter((item) => {
      const isNewRow = item.originalIndex >= (result?.rows.length ?? 0);
      if (isNewRow) return true;

      return fields.some((field) => {
        const val = getCellValue(item.originalIndex, field.name);
        if (val === null || val === undefined) return false;
        return String(val).toLowerCase().includes(term);
      });
    });
  }, [allRows, localSearchTerm, fields, getCellValue, result]);

  // Rotina de exportação rápida de dados
  const exportData = (format: "csv" | "json" | "markdown") => {
    if (!result || result.rows.length === 0) return;

    const rows = result.rows;
    let exportText = "";

    if (format === "json") {
      exportText = JSON.stringify(rows, null, 2);
    } else if (format === "csv") {
      const headers = fields.map((f) => f.name);
      const csvLines = [
        headers.join(","),
        ...rows.map((row) =>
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
        ...rows.map((row) =>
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
    const filename = `${selectedTable ? selectedTable.name : "export"}_screen.${ext}`;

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
      t("Exportação concluída"),
      t("Arquivo {{v0}} baixado com sucesso!", { v0: filename })
    );
    setShowExportDropdown(false);
  };

  // Range de seleção baseado em índices visuais
  const getSelectedRange = useCallback(() => {
    if (!selectionAnchor || !selectionEnd) return null;
    const anchorCol = fields.findIndex((f) => f.name === selectionAnchor.field);
    const endCol = fields.findIndex((f) => f.name === selectionEnd.field);

    const anchorVisualIdx = allRows.findIndex(
      (item) => item.originalIndex === selectionAnchor.rowIndex,
    );
    const endVisualIdx = allRows.findIndex(
      (item) => item.originalIndex === selectionEnd.rowIndex,
    );

    if (anchorVisualIdx === -1 || endVisualIdx === -1) return null;

    return {
      minRow: Math.min(anchorVisualIdx, endVisualIdx),
      maxRow: Math.max(anchorVisualIdx, endVisualIdx),
      minCol: Math.min(anchorCol, endCol),
      maxCol: Math.max(anchorCol, endCol),
    };
  }, [selectionAnchor, selectionEnd, fields, allRows]);

  const isCellInRange = useCallback(
    (originalRowIndex: number, field: string) => {
      const range = getSelectedRange();
      if (!range) return false;

      const visualIdx = allRows.findIndex(
        (item) => item.originalIndex === originalRowIndex,
      );
      if (visualIdx === -1) return false;

      const colIndex = fields.findIndex((f) => f.name === field);
      return (
        visualIdx >= range.minRow &&
        visualIdx <= range.maxRow &&
        colIndex >= range.minCol &&
        colIndex <= range.maxCol
      );
    },
    [getSelectedRange, fields, allRows],
  );

  const getSelectedRangeText = useCallback(() => {
    const range = getSelectedRange();
    if (!range) return "";
    const lines: string[] = [];
    for (let r = range.minRow; r <= range.maxRow; r++) {
      const originalIdx = allRows[r]?.originalIndex;
      if (originalIdx === undefined) continue;
      const line: string[] = [];
      for (let c = range.minCol; c <= range.maxCol; c++) {
        line.push(formatValue(getCellValue(originalIdx, fields[c].name)));
      }
      lines.push(line.join("\t"));
    }
    return lines.join("\n");
  }, [getSelectedRange, fields, getCellValue, allRows]);

  const applyDeleteToRange = useCallback(() => {
    const range = getSelectedRange();
    if (!range) return;
    updateChangesWithUndo((prev) => {
      const next = { ...prev };
      for (let r = range.minRow; r <= range.maxRow; r++) {
        const originalIdx = allRows[r]?.originalIndex;
        if (originalIdx === undefined) continue;
        const rowKey = String(originalIdx);
        const rowChanges = { ...(next[rowKey] ?? {}) };
        for (let c = range.minCol; c <= range.maxCol; c++) {
          rowChanges[fields[c].name] = null;
        }
        next[rowKey] = rowChanges;
      }
      return next;
    });
  }, [getSelectedRange, fields, updateChangesWithUndo, allRows]);

  const applyPasteData = useCallback(
    (text: string, verticalOnly: boolean) => {
      const lines = text.split("\n");
      if (lines.length > 0 && lines[lines.length - 1] === "") {
        lines.pop();
      }

      const pasteData = lines.map((line) => line.split("\t"));
      const pasteRows = pasteData.length;
      const pasteCols = pasteData[0]?.length ?? 0;

      let startRow: number;
      let startCol: number;
      let targetRows: number;
      let targetCols: number;
      let fillMode: "range-fill" | "range-spread" | "vertical" | "horizontal";

      const range = getSelectedRange();

      if (range) {
        startRow = range.minRow;
        startCol = range.minCol;
        targetRows = range.maxRow - range.minRow + 1;
        targetCols = range.maxCol - range.minCol + 1;
        fillMode =
          pasteRows === 1 && pasteCols === 1 ? "range-fill" : "range-spread";
      } else if (selectedCell) {
        const visualIdx = allRows.findIndex(
          (item) => item.originalIndex === selectedCell.rowIndex,
        );
        startRow = visualIdx !== -1 ? visualIdx : selectedCell.rowIndex;
        startCol = fields.findIndex((f) => f.name === selectedCell.field);
        targetRows = pasteRows;
        targetCols = pasteCols;
        fillMode = verticalOnly ? "vertical" : "horizontal";
      } else {
        return;
      }

      if (fillMode === "range-fill") {
        const value = parseEditableValue(pasteData[0][0]);
        updateChangesWithUndo((prev) => {
          const next = { ...prev };
          for (let r = 0; r < targetRows; r++) {
            const visualRowIndex = startRow + r;
            const originalIdx = allRows[visualRowIndex]?.originalIndex;
            if (originalIdx === undefined) continue;
            const rowKey = String(originalIdx);
            const rowChanges = { ...(next[rowKey] ?? {}) };
            for (let c = 0; c < targetCols; c++) {
              const fieldIndex = startCol + c;
              if (fieldIndex >= fields.length) break;
              rowChanges[fields[fieldIndex].name] = value;
            }
            next[rowKey] = rowChanges;
          }
          return next;
        });
      } else if (fillMode === "vertical") {
        const overflow = Math.max(0, startRow + pasteRows - totalRows);
        if (overflow > 0) setAppendedRowCount((prev) => prev + overflow);

        updateChangesWithUndo((prev) => {
          const next = { ...prev };
          for (let r = 0; r < pasteRows; r++) {
            const visualRowIndex = startRow + r;

            let originalIdx: number;
            if (visualRowIndex < allRows.length) {
              originalIdx = allRows[visualRowIndex].originalIndex;
            } else {
              originalIdx =
                (result?.rows.length ?? 0) + (visualRowIndex - allRows.length);
            }

            const rowKey = String(originalIdx);
            const rowChanges = { ...(next[rowKey] ?? {}) };
            rowChanges[selectedCell!.field] = parseEditableValue(
              pasteData[r]?.[0] ?? "",
            );
            next[rowKey] = rowChanges;
          }
          return next;
        });
      } else {
        const overflow = Math.max(0, startRow + pasteRows - totalRows);
        if (overflow > 0) setAppendedRowCount((prev) => prev + overflow);

        updateChangesWithUndo((prev) => {
          const next = { ...prev };
          for (let r = 0; r < pasteRows; r++) {
            const visualRowIndex = startRow + r;

            let originalIdx: number;
            if (visualRowIndex < allRows.length) {
              originalIdx = allRows[visualRowIndex].originalIndex;
            } else {
              originalIdx =
                (result?.rows.length ?? 0) + (visualRowIndex - allRows.length);
            }

            const rowKey = String(originalIdx);
            const rowChanges = { ...(next[rowKey] ?? {}) };
            for (let c = 0; c < pasteData[r].length; c++) {
              const fieldIndex = startCol + c;
              if (fillMode === "range-spread" && c >= targetCols) break;
              if (fieldIndex >= fields.length) break;
              rowChanges[fields[fieldIndex].name] = parseEditableValue(
                pasteData[r][c],
              );
            }
            next[rowKey] = rowChanges;
          }
          return next;
        });
      }
    },
    [
      getSelectedRange,
      selectedCell,
      fields,
      totalRows,
      updateChangesWithUndo,
      allRows,
      result,
    ],
  );

  const handlePasteProgrammatic = useCallback(
    async (shiftKey: boolean) => {
      if (!canEdit || isMutationLoading) return;
      try {
        const text = await navigator.clipboard.readText();
        if (text) applyPasteData(text, shiftKey);
      } catch {
        // Clipboard API indisponível
      }
    },
    [canEdit, isMutationLoading, applyPasteData],
  );

  const handleCellMouseDown = useCallback(
    (e: React.MouseEvent, rowIndex: number, field: string) => {
      if (e.button !== 0) return;
      e.preventDefault();
      dragStateRef.current = {
        active: true,
        start: { rowIndex, field },
        end: { rowIndex, field },
      };
      setSelectionAnchor({ rowIndex, field });
      setSelectionEnd({ rowIndex, field });
      setEditingCell(null);
      setSelectedCell(null);
      focusTable();
    },
    [focusTable],
  );

  const handleCellMouseEnter = useCallback(
    (rowIndex: number, field: string) => {
      if (dragStateRef.current.active) {
        dragStateRef.current.end = { rowIndex, field };
        setSelectionEnd({ rowIndex, field });
      }
    },
    [],
  );

  const handleTableKeyDown = useCallback(
    (e: React.KeyboardEvent) => {
      if (editingCell) return;

      const activeSelection =
        selectionAnchor && selectionEnd
          ? { anchor: selectionAnchor, end: selectionEnd }
          : null;

      if ((e.ctrlKey || e.metaKey) && e.key === "c" && !e.shiftKey) {
        e.preventDefault();
        if (activeSelection) {
          const lines = getSelectedRangeText();
          if (lines) copyToClipboard(lines);
        } else if (selectedCell) {
          copyToClipboard(
            formatValue(
              getCellValue(selectedCell.rowIndex, selectedCell.field),
            ),
          );
        }
        return;
      }

      if ((e.ctrlKey || e.metaKey) && e.key === "v") {
        e.preventDefault();
        handlePasteProgrammatic(e.shiftKey);
        return;
      }

      if ((e.ctrlKey || e.metaKey) && e.key === "z" && !e.shiftKey) {
        e.preventDefault();
        applyUndo();
        return;
      }

      if (!selectedCell && !activeSelection) return;

      const currentCell = selectedCell ?? selectionAnchor!;
      const { rowIndex, field } = currentCell;

      const visualRowIndex = allRows.findIndex(
        (item) => item.originalIndex === rowIndex,
      );
      if (visualRowIndex === -1) return;

      const colIndex = fields.findIndex((f) => f.name === field);
      const maxCols = fields.length - 1;
      const maxRows = totalRows - 1;

      if (e.key.length === 1 && !e.ctrlKey && !e.metaKey && !e.altKey) {
        e.preventDefault();
        setSelectionAnchor(null);
        setSelectionEnd(null);
        startEditing(rowIndex, field);
        setDraftValue(e.key);
        return;
      }

      switch (e.key) {
        case "ArrowUp":
          e.preventDefault();
          setSelectionAnchor(null);
          setSelectionEnd(null);
          if (visualRowIndex > 0) {
            const prevRowOriginalIndex = allRows[visualRowIndex - 1].originalIndex;
            setSelectedCell({ rowIndex: prevRowOriginalIndex, field });
          }
          break;
        case "ArrowDown":
          e.preventDefault();
          setSelectionAnchor(null);
          setSelectionEnd(null);
          if (visualRowIndex < maxRows) {
            const nextRowOriginalIndex = allRows[visualRowIndex + 1].originalIndex;
            setSelectedCell({ rowIndex: nextRowOriginalIndex, field });
          }
          break;
        case "ArrowLeft":
          e.preventDefault();
          setSelectionAnchor(null);
          setSelectionEnd(null);
          if (colIndex > 0)
            setSelectedCell({
              rowIndex,
              field: fields[colIndex - 1].name,
            });
          break;
        case "ArrowRight":
          e.preventDefault();
          setSelectionAnchor(null);
          setSelectionEnd(null);
          if (colIndex < maxCols)
            setSelectedCell({
              rowIndex,
              field: fields[colIndex + 1].name,
            });
          break;
        case "Tab":
          e.preventDefault();
          setSelectionAnchor(null);
          setSelectionEnd(null);
          if (e.shiftKey) {
            if (colIndex > 0) {
              setSelectedCell({
                rowIndex,
                field: fields[colIndex - 1].name,
              });
            } else if (visualRowIndex > 0) {
              const prevRowOriginalIndex = allRows[visualRowIndex - 1].originalIndex;
              setSelectedCell({
                rowIndex: prevRowOriginalIndex,
                field: fields[maxCols].name,
              });
            }
          } else {
            if (colIndex < maxCols) {
              setSelectedCell({
                rowIndex,
                field: fields[colIndex + 1].name,
              });
            } else if (visualRowIndex < maxRows) {
              const nextRowOriginalIndex = allRows[visualRowIndex + 1].originalIndex;
              setSelectedCell({
                rowIndex: nextRowOriginalIndex,
                field: fields[0].name,
              });
            }
          }
          break;
        case "Enter":
          e.preventDefault();
          setSelectionAnchor(null);
          setSelectionEnd(null);
          startEditing(rowIndex, field);
          break;
        case "Escape":
          setSelectedCell(null);
          setSelectionAnchor(null);
          setSelectionEnd(null);
          break;
        case "Delete":
          if (activeSelection && canEdit && !isMutationLoading) {
            e.preventDefault();
            applyDeleteToRange();
          }
          break;
      }
    },
    [
      selectedCell,
      selectionAnchor,
      selectionEnd,
      editingCell,
      fields,
      totalRows,
      getCellValue,
      startEditing,
      canEdit,
      isMutationLoading,
      applyUndo,
      getSelectedRangeText,
      handlePasteProgrammatic,
      applyDeleteToRange,
      allRows,
    ],
  );

  const saveChanges = async () => {
    if (!result || !onSaveChanges) return;

    const updates: Array<{
      key: Record<string, unknown>;
      changes: Record<string, unknown>;
    }> = [];
    const inserts: Record<string, unknown>[] = [];

    Object.entries(changes).forEach(([rowIndex, rowChanges]) => {
      const idx = Number(rowIndex);
      if (idx < result.rows.length) {
        updates.push({
          key: getRowKey(result.rows[idx]),
          changes: rowChanges,
        });
      } else {
        inserts.push(rowChanges);
      }
    });

    const totalChanges = updates.length + inserts.length;
    const confirmed = onConfirmSaveChanges
      ? await onConfirmSaveChanges(totalChanges)
      : true;
    if (!confirmed) return;

    if (updates.length > 0) {
      await onSaveChanges(updates);
    }
    if (inserts.length > 0 && onBatchInsertRows) {
      await onBatchInsertRows(inserts);
    }

    setChanges({});
    setAppendedRowCount(0);
    setSelectionAnchor(null);
    setSelectionEnd(null);
    setSelectedCell(null);
    undoStackRef.current = [];
  };

  const selectedRowIndex = selectedCell?.rowIndex ?? null;
  const selectedRow =
    selectedRowIndex !== null &&
    selectedRowIndex < (result?.rows.length ?? 0)
      ? (result?.rows[selectedRowIndex] ?? null)
      : null;
  const selectedRowKey = selectedRow ? getRowKey(selectedRow) : null;

  if (isLoading) {
    return (
      <div className="flex flex-col items-center justify-center h-full text-slate-500 gap-3 font-sans">
        <div className="animate-spin rounded-full h-8 w-8 border-2 border-transparent border-t-primary-500" />
        <span className="text-sm">
          {isExplain ? t("Analisando query...") : t("Executando consulta...")}
        </span>
      </div>
    );
  }

  if (error) {
    return (
      <div className="p-6 h-full overflow-auto">
        <div className="bg-red-500/10 border border-red-500/20 rounded-xl p-4 text-red-400 font-mono text-sm">
          <p className="font-bold mb-2 uppercase tracking-wider text-xs">{t("Erro da Consulta")}</p>
          <p className="whitespace-pre-wrap">{error}</p>
          {onRetry && (
            <Button
              variant="secondary"
              size="sm"
              onClick={onRetry}
              className="mt-4 gap-1.5 font-sans text-slate-100"
            >
              <RotateCw className="h-3.5 w-3.5" />{t("Tentar novamente")}</Button>
          )}
        </div>
      </div>
    );
  }

  if (!result) {
    return (
      <div className="flex flex-col items-center justify-center h-full text-slate-500 space-y-4 font-sans">
        <div className="rounded-full bg-white/5 p-4">
          <Database className="h-8 w-8 opacity-20" />
        </div>
        <p className="text-sm">{isMongo ? t("Selecione uma coleção ou escreva uma consulta para ver os documentos.") : t("Selecione uma tabela ou escreva uma query para ver os dados.")}</p>
      </div>
    );
  }

  return (
    <div className="flex flex-col h-full overflow-hidden bg-[#0a0a0c]">
      {isExplain && (
        <div className="px-4 py-2 border-b border-amber-500/20 bg-amber-500/5 text-xs text-amber-400 font-semibold uppercase tracking-wider flex items-center gap-2 font-sans">
          <Zap className="h-3.5 w-3.5" />{t("Plano de Execução (EXPLAIN)")}</div>
      )}
      <div className="flex flex-wrap items-center gap-2 border-b border-white/10 bg-black/30 px-3 py-2">
        <Button
          variant="primary"
          size="sm"
          onClick={saveChanges}
          disabled={!canEdit || pendingChangeCount === 0 || isMutationLoading}
          isLoading={isMutationLoading && pendingChangeCount > 0}
          className="gap-1.5 font-sans"
        >
          <Save className="h-3.5 w-3.5" />{t("Salvar alterações")}{pendingChangeCount > 0 && ` (${pendingChangeCount})`}
        </Button>
        <Button
          variant="secondary"
          size="sm"
          onClick={() => {
            clearChangesWithUndo({});
            setSelectionAnchor(null);
            setSelectionEnd(null);
          }}
          disabled={pendingChangeCount === 0 || isMutationLoading}
          className="gap-1.5 font-sans"
        >
          <Undo2 className="h-3.5 w-3.5" />{t("Descartar")}</Button>
        <div className="h-5 w-px bg-white/10" />
        <Button
          variant="secondary"
          size="sm"
          onClick={() => onInsertRow?.()}
          disabled={!canInsert || isMutationLoading}
          className="gap-1.5 font-sans"
        >
          <Plus className="h-3.5 w-3.5" />{isMongo ? t("Novo documento") : t("Nova linha")}</Button>
        <Button
          variant="secondary"
          size="sm"
          onClick={() => selectedRowKey && onDuplicateRow?.(selectedRowKey)}
          disabled={
            !canEdit || !selectedRowKey || !onDuplicateRow || isMutationLoading
          }
          className="gap-1.5 font-sans"
        >
          <Copy className="h-3.5 w-3.5" />{t("Duplicar")}</Button>
        <Button
          variant="danger"
          size="sm"
          onClick={() => selectedRowKey && onDeleteRow?.(selectedRowKey)}
          disabled={
            !canEdit || !selectedRowKey || !onDeleteRow || isMutationLoading
          }
          className="gap-1.5 font-sans"
        >
          <Trash2 className="h-3.5 w-3.5" />{t("Excluir")}</Button>
        <div className="h-5 w-px bg-white/10" />

        {/* Exportar */}
        <div className="relative">
          <Button
            variant="secondary"
            size="sm"
            onClick={() => setShowExportDropdown((prev) => !prev)}
            className="gap-1.5 font-sans"
          >
            <Download className="h-3.5 w-3.5" />{t("Exportar")}</Button>
          {showExportDropdown && (
            <>
              <div
                className="fixed inset-0 z-30"
                onClick={() => setShowExportDropdown(false)}
              />
              <div className="absolute left-0 mt-1 w-52 rounded-xl border border-white/10 bg-slate-900 p-1.5 shadow-2xl shadow-black/80 z-40">
                <div className="px-2.5 py-1 text-[10px] font-bold uppercase tracking-wider text-slate-500 font-sans select-none">{t("Dados em Tela")}</div>
                <button
                  onClick={() => exportData("csv")}
                  className="w-full text-left rounded-lg px-2.5 py-1.5 text-xs text-slate-300 hover:bg-white/5 hover:text-slate-100 transition-colors font-sans"
                >{t("Exportar como CSV")}</button>
                <button
                  onClick={() => exportData("json")}
                  className="w-full text-left rounded-lg px-2.5 py-1.5 text-xs text-slate-300 hover:bg-white/5 hover:text-slate-100 transition-colors font-sans"
                >{t("Exportar como JSON")}</button>
                <button
                  onClick={() => exportData("markdown")}
                  className="w-full text-left rounded-lg px-2.5 py-1.5 text-xs text-slate-300 hover:bg-white/5 hover:text-slate-100 transition-colors font-sans"
                >{t("Exportar como Markdown")}</button>

                {onExportAllRows && (
                  <>
                    <div className="h-px bg-white/10 my-1" />
                    <div className="px-2.5 py-1 text-[10px] font-bold uppercase tracking-wider text-slate-500 font-sans select-none">{isMongo ? t("Coleção/Consulta Completa") : t("Tabela/Consulta Completa")}</div>
                    <button
                      onClick={async () => {
                        setShowExportDropdown(false);
                        setIsExportingAll(true);
                        await onExportAllRows("csv");
                        setIsExportingAll(false);
                      }}
                      className="w-full text-left rounded-lg px-2.5 py-1.5 text-xs text-slate-300 hover:bg-white/5 hover:text-slate-100 transition-colors font-sans flex items-center justify-between"
                      disabled={isExportingAll}
                    >
                      <span>{t("Exportar como CSV")}</span>
                      {isExportingAll && (
                        <div className="animate-spin rounded-full h-3 w-3 border border-transparent border-t-primary-500" />
                      )}
                    </button>
                    <button
                      onClick={async () => {
                        setShowExportDropdown(false);
                        setIsExportingAll(true);
                        await onExportAllRows("json");
                        setIsExportingAll(false);
                      }}
                      className="w-full text-left rounded-lg px-2.5 py-1.5 text-xs text-slate-300 hover:bg-white/5 hover:text-slate-100 transition-colors font-sans flex items-center justify-between"
                      disabled={isExportingAll}
                    >
                      <span>{t("Exportar como JSON")}</span>
                      {isExportingAll && (
                        <div className="animate-spin rounded-full h-3 w-3 border border-transparent border-t-primary-500" />
                      )}
                    </button>
                    <button
                      onClick={async () => {
                        setShowExportDropdown(false);
                        setIsExportingAll(true);
                        await onExportAllRows("markdown");
                        setIsExportingAll(false);
                      }}
                      className="w-full text-left rounded-lg px-2.5 py-1.5 text-xs text-slate-300 hover:bg-white/5 hover:text-slate-100 transition-colors font-sans flex items-center justify-between"
                      disabled={isExportingAll}
                    >
                      <span>{t("Exportar como Markdown")}</span>
                      {isExportingAll && (
                        <div className="animate-spin rounded-full h-3 w-3 border border-transparent border-t-primary-500" />
                      )}
                    </button>
                  </>
                )}
              </div>
            </>
          )}
        </div>

        {/* Detalhes do Registro */}
        <Button
          variant="secondary"
          size="sm"
          onClick={() => setShowRecordDetails((prev) => !prev)}
          disabled={!selectedRow}
          className={cn(
            "gap-1.5 transition-colors font-sans",
            showRecordDetails && "bg-white/5 border-primary-500/30 text-primary-400"
          )}
        >
          <Columns className="h-3.5 w-3.5" />{isMongo ? t("Detalhes do Documento") : t("Detalhes do Registro")}</Button>

        {/* Filtro Rápido e Atualizar */}
        <div className="ml-auto flex items-center gap-3">
          <div className="relative max-w-[200px] w-full">
            <Search className="absolute left-2.5 top-1/2 -translate-y-1/2 h-3.5 w-3.5 text-slate-500" />
            <input
              type="text"
              placeholder={isMongo ? t("Filtrar documentos...") : t("Filtrar registros...")}
              value={localSearchTerm}
              onChange={(e) => setLocalSearchTerm(e.target.value)}
              className="w-full bg-slate-950/40 border border-white/10 rounded-lg py-1.5 pl-8 pr-3 text-xs text-slate-200 placeholder-slate-500 focus:outline-none focus:ring-1 focus:ring-primary-500/50 focus:border-primary-500/50 transition-all font-sans"
            />
          </div>
          <Button
            variant="ghost"
            size="sm"
            onClick={onRefresh}
            disabled={!onRefresh || isMutationLoading}
            className="gap-1.5 font-sans"
          >
            <RotateCw className="h-3.5 w-3.5" />{t("Atualizar")}</Button>
        </div>

        {!canEdit &&
          selectedTable &&
          !isExplain &&
          primaryKeyColumns.length === 0 && (
            <span className="text-xs text-amber-400/80 font-sans">{isMongo ? t("Edição de campos, duplicação e exclusão exigem o campo _id no documento.") : t("Edição de células, duplicação e exclusão exigem primary key na tabela.")}</span>
          )}
      </div>

      <div className="flex-1 flex overflow-hidden min-h-0 relative">
        <div
          ref={tableRef}
          tabIndex={0}
          onKeyDown={handleTableKeyDown}
          onScroll={handleScroll}
          className="flex-1 overflow-auto custom-scrollbar outline-none focus:outline-none select-none"
        >
          <table className="w-full text-left border-collapse min-w-full">
            <thead className="sticky top-0 z-10 bg-slate-900 border-b border-white/10">
              <tr>
                {result.fields.map((field) => {
                  const isSorted = sortColumn === field.name;
                  return (
                    <th
                      key={field.name}
                      onClick={() => handleSort(field.name)}
                      className="group px-4 py-3 text-xs font-bold text-slate-400 uppercase tracking-wider border-r border-white/5 whitespace-nowrap cursor-pointer hover:bg-slate-800 transition-colors select-none font-sans"
                    >
                      <div className="flex items-center gap-1.5 justify-between font-sans">
                        <span>{field.name}</span>
                        <div className="flex items-center text-slate-500">
                          {isSorted ? (
                            sortDirection === "asc" ? (
                              <ChevronUp className="h-3.5 w-3.5 text-primary-400" />
                            ) : (
                              <ChevronDown className="h-3.5 w-3.5 text-primary-400" />
                            )
                          ) : (
                            <ChevronsUpDown className="h-3.5 w-3.5 opacity-0 group-hover:opacity-100 hover:text-slate-300 transition-opacity" />
                          )}
                        </div>
                      </div>
                    </th>
                  );
                })}
              </tr>
            </thead>
            <tbody className="divide-y divide-white/5">
              {filteredRows.length === 0 && (
                <tr>
                  <td
                    colSpan={Math.max(result.fields.length, 1)}
                    className="px-4 py-10 text-center text-sm text-slate-500 font-sans"
                  >
                    {localSearchTerm.trim()
                      ? (isMongo ? t("Nenhum documento corresponde ao filtro aplicado.") : t("Nenhum registro corresponde ao filtro aplicado."))
                      : (isMongo ? t("A consulta executou com sucesso, mas não retornou documentos.") : t("A consulta executou com sucesso, mas não retornou registros."))}
                  </td>
                </tr>
              )}
              {filteredRows.map((item, i) => (
                <tr key={i}>
                  {result.fields.map((field) => {
                    const val = getCellValue(item.originalIndex, field.name);
                    const isSingleSelected =
                      selectedCell?.rowIndex === item.originalIndex &&
                      selectedCell?.field === field.name;
                    const isInRange =
                      !selectedCell && isCellInRange(item.originalIndex, field.name);
                    const isAnchor =
                      selectionAnchor?.rowIndex === item.originalIndex &&
                      selectionAnchor?.field === field.name &&
                      (selectionEnd?.rowIndex !== selectionAnchor?.rowIndex ||
                        selectionEnd?.field !== selectionAnchor?.field);
                    const hasChange =
                      changes[String(item.originalIndex)]?.[field.name] !== undefined;
                    const isNewRow = item.originalIndex >= (result?.rows.length ?? 0);
                    const isEditingThisCell =
                      editingCell?.rowIndex === item.originalIndex &&
                      editingCell?.field === field.name;

                    return (
                      <td
                        key={field.name}
                        onMouseDown={(e) =>
                          handleCellMouseDown(e, item.originalIndex, field.name)
                        }
                        onMouseEnter={() =>
                          handleCellMouseEnter(item.originalIndex, field.name)
                        }
                        onDoubleClick={() => startEditing(item.originalIndex, field.name)}
                        className={cn(
                          "px-4 py-2 text-sm text-slate-300 font-mono whitespace-nowrap border-r border-white/5",
                          !isEditingThisCell && "max-w-xs truncate",
                          canEdit && "cursor-cell",
                          isSingleSelected &&
                            !hasChange &&
                            "ring-1 ring-inset ring-primary-500/40 bg-primary-500/10",
                          isInRange &&
                            !hasChange &&
                            "bg-primary-500/10",
                          isAnchor &&
                            !hasChange &&
                            "ring-1 ring-inset ring-primary-400/60 bg-primary-500/15",
                          hasChange &&
                            "bg-amber-500/10 text-amber-100 ring-1 ring-inset ring-amber-400/20",
                          isNewRow &&
                            !hasChange &&
                            !isInRange &&
                            !isSingleSelected &&
                            "bg-white/[0.02]",
                        )}
                      >
                        {isEditingThisCell ? (
                          <input
                            autoFocus
                            value={draftValue}
                            onChange={(event) =>
                              setDraftValue(event.target.value)
                            }
                            onBlur={commitCell}
                            onKeyDown={(event) => {
                              if (event.key === "Enter") commitCell();
                              if (event.key === "Escape") {
                                setEditingCell(null);
                                setTimeout(() => focusTable(), 0);
                              }
                              if (event.key === "Tab") {
                                event.preventDefault();
                                commitCell();
                              }
                            }}
                            className="min-w-[280px] w-auto rounded-md border border-primary-500/50 bg-slate-950 px-2.5 py-1.5 text-sm text-slate-100 outline-none ring-2 ring-primary-500/20"
                          />
                        ) : val === null || val === undefined ? (
                          <span className="text-slate-500/60 italic font-sans select-none">[NULL]</span>
                        ) : (
                          formatValue(val)
                        )}
                      </td>
                    );
                  })}
                </tr>
              ))}
            </tbody>
          </table>
        </div>

        {/* Painel lateral de detalhes do registro (Visualização vertical) */}
        {showRecordDetails && selectedRow && (
          <div className="w-80 border-l border-white/10 bg-slate-950/95 flex flex-col h-full overflow-hidden flex-shrink-0 animate-in slide-in-from-right duration-200">
            <div className="flex items-center justify-between p-3 border-b border-white/10 bg-black/20 font-sans">
              <span className="text-xs font-bold uppercase tracking-wider text-slate-400 font-sans">{isMongo ? t("Detalhes do Documento") : t("Detalhes do Registro")}</span>
              <button
                onClick={() => setShowRecordDetails(false)}
                className="text-slate-500 hover:text-slate-300 transition-colors"
              >
                <X className="h-4 w-4" />
              </button>
            </div>
            <div className="flex-1 overflow-y-auto p-4 space-y-4 custom-scrollbar">
              {fields.map((field) => {
                const val = getCellValue(selectedRowIndex!, field.name);
                const isNullValue = val === null || val === undefined;
                const hasChange = changes[String(selectedRowIndex!)]?.[field.name] !== undefined;

                return (
                  <div key={field.name} className="space-y-1">
                    <div className="flex justify-between items-center text-xs">
                      <span className="font-semibold text-slate-400 font-mono truncate mr-2">
                        {field.name}
                      </span>
                      {hasChange && (
                        <span className="text-[10px] text-amber-400 bg-amber-500/10 px-1.5 py-0.5 rounded border border-amber-500/20 font-sans">{t("Modificado")}</span>
                      )}
                    </div>
                    <div
                      className={cn(
                        "rounded-lg bg-white/5 border border-white/10 p-2.5 font-mono text-xs text-slate-200 break-words min-h-[34px]",
                        hasChange && "border-amber-500/30 bg-amber-500/5",
                        isNullValue && "italic text-slate-500/60"
                      )}
                    >
                      {isNullValue ? "NULL" : formatValue(val)}
                    </div>
                  </div>
                );
              })}
            </div>
          </div>
        )}
      </div>

      <div className="p-3 border-t border-white/10 bg-black/40 flex justify-between items-center text-xs text-slate-500 font-sans">
        <div className="flex items-center gap-3">
          <div>
            <span className="font-mono text-slate-300">{result.rowCount}</span>{" "}
            {result.rowCount === 1
              ? (isMongo ? t("documento") : t("registro"))
              : (isMongo ? t("documentos") : t("registros"))}
            {result.truncated && (
              <span className="ml-2 text-amber-400">{isMongo ? t("(Truncado em 1000 documentos)") : t("(Truncado em 1000 linhas)")}</span>
            )}
          </div>
          {isFetchingMore && (
            <div className="flex items-center gap-1.5 text-primary-400 font-medium">
              <div className="animate-spin rounded-full h-3 w-3 border border-transparent border-t-primary-500" />
              <span>{t("Carregando mais...")}</span>
            </div>
          )}
        </div>
        <div className="font-mono">{getEngineLabel(engine)}</div>
      </div>
    </div>
  );
}

function formatValue(val: unknown): string {
  if (val === null || val === undefined) return "NULL";
  if (typeof val === "boolean") return val ? "TRUE" : "FALSE";
  if (typeof val === "object") return JSON.stringify(val);
  return String(val);
}

function toEditableValue(val: unknown): string {
  if (val === null || val === undefined) return "NULL";
  if (typeof val === "object") return JSON.stringify(val);
  return String(val);
}

function parseEditableValue(value: string): unknown {
  if (value.toUpperCase() === "NULL") return null;
  if (value.toUpperCase() === "TRUE") return true;
  if (value.toUpperCase() === "FALSE") return false;
  if (/^-?\d+$/.test(value)) return Number(value);
  if (/^-?\d+\.\d+$/.test(value)) return Number(value);
  const trimmed = value.trim();
  if (
    (trimmed.startsWith("{") && trimmed.endsWith("}")) ||
    (trimmed.startsWith("[") && trimmed.endsWith("]"))
  ) {
    try {
      return JSON.parse(trimmed);
    } catch {
      return value;
    }
  }
  return value;
}

function valuesEqual(left: unknown, right: unknown) {
  return JSON.stringify(left) === JSON.stringify(right);
}

function isDate(val: unknown): boolean {
  if (val instanceof Date) return true;
  if (typeof val === "string") {
    // Regex simples para ISO Date/DateTime ou formatos comuns de banco de dados
    return /^\d{4}-\d{2}-\d{2}(T\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:?(\d{2})?)?)?$/.test(
      val,
    );
  }
  return false;
}
