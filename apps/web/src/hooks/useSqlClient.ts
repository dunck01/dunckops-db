import { useQuery, useMutation } from "@tanstack/react-query";
import { api } from "../lib/api";

export interface DatabaseSchemaColumn {
  name: string;
  type: string;
  nullable: boolean;
  default: string | null;
  isPrimaryKey: boolean;
}

export interface DatabaseSchemaTable {
  schema: string;
  name: string;
  type: string;
  columns: DatabaseSchemaColumn[];
}

export interface QueryResult {
  rows: Record<string, unknown>[];
  rowCount: number;
  fields: { name: string; dataTypeID: number }[];
  truncated: boolean;
  payloadTruncated?: boolean;
}

export interface TableRowMutationPayload {
  id: string;
  schema: string;
  table: string;
  key?: Record<string, unknown>;
  values?: Record<string, unknown>;
  changes?: Record<string, unknown>;
}

export function useDatabaseSchema(id: string | undefined) {
  return useQuery({
    queryKey: ["database-schema", id],
    queryFn: async () => {
      const res = await api.get(`/databases/${id}/schema`);
      return res.data.schema as DatabaseSchemaTable[];
    },
    enabled: !!id,
  });
}

export function useExecuteQuery() {
  return useMutation({
    mutationFn: async ({
      id,
      query,
      readOnly = true,
      signal,
      maxRows,
    }: {
      id: string;
      query: string;
      readOnly?: boolean;
      signal?: AbortSignal;
      maxRows?: number;
    }) => {
      const res = await api.post(
        `/databases/${id}/query`,
        { query, readOnly, maxRows },
        { signal },
      );
      return res.data as QueryResult;
    },
  });
}

export function useUpdateTableRow() {
  return useMutation({
    mutationFn: async ({
      id,
      schema,
      table,
      key = {},
      changes = {},
    }: TableRowMutationPayload) => {
      const res = await api.post(`/databases/${id}/table-rows/update`, {
        schema,
        table,
        key,
        changes,
      });
      return res.data as { affectedRows: number };
    },
  });
}

export function useInsertTableRow() {
  return useMutation({
    mutationFn: async ({
      id,
      schema,
      table,
      values = {},
    }: TableRowMutationPayload) => {
      const res = await api.post(`/databases/${id}/table-rows/insert`, {
        schema,
        table,
        values,
      });
      return res.data as { affectedRows: number };
    },
  });
}

export function useDeleteTableRow() {
  return useMutation({
    mutationFn: async ({
      id,
      schema,
      table,
      key = {},
    }: TableRowMutationPayload) => {
      const res = await api.post(`/databases/${id}/table-rows/delete`, {
        schema,
        table,
        key,
      });
      return res.data as { affectedRows: number };
    },
  });
}

export function useDuplicateTableRow() {
  return useMutation({
    mutationFn: async ({
      id,
      schema,
      table,
      key = {},
    }: TableRowMutationPayload) => {
      const res = await api.post(`/databases/${id}/table-rows/duplicate`, {
        schema,
        table,
        key,
      });
      return res.data as { affectedRows: number };
    },
  });
}
