export type ID = string;
export type ISODateString = string;

export interface PaginationMeta {
  page: number;
  pageSize: number;
  total: number;
}

export interface ErrorResponse {
  error: string;
  message?: string;
  details?: unknown;
}

export interface PagedResult<T> {
  items: T[];
  totalCount: number;
  pageNumber: number;
  pageSize: number;
}
