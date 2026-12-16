import { t } from '../../lib/i18n';
import { ChevronLeft, ChevronRight, ChevronsLeft, ChevronsRight } from 'lucide-react';
import { Button } from './Button';

interface PaginationProps {
  page: number;
  pageSize: number;
  totalCount: number;
  onPageChange: (page: number) => void;
  onPageSizeChange: (pageSize: number) => void;
  pageSizeOptions?: number[];
}

export const Pagination = ({
  page,
  pageSize,
  totalCount,
  onPageChange,
  onPageSizeChange,
  pageSizeOptions = [10, 20, 50, 100],
}: PaginationProps) => {
  const totalPages = Math.ceil(totalCount / pageSize);
  const isFirstPage = page === 1;
  const isLastPage = page === totalPages || totalPages === 0;

  return (
    <div className="flex items-center justify-between border-t border-white/5 bg-slate-950/30 px-4 py-3 sm:px-6">
      <div className="flex flex-1 justify-between sm:hidden">
        <Button
          variant="secondary"
          onClick={() => onPageChange(page - 1)}
          disabled={isFirstPage}
        >{t("Anterior")}</Button>
        <Button
          variant="secondary"
          onClick={() => onPageChange(page + 1)}
          disabled={isLastPage}
        >{t("Próximo")}</Button>
      </div>
      <div className="hidden sm:flex sm:flex-1 sm:items-center sm:justify-between">
        <div className="flex items-center gap-4">
          <p className="text-sm text-slate-400">{t("Mostrando")} <span className="font-medium text-slate-200">{totalCount === 0 ? 0 : (page - 1) * pageSize + 1}</span> {t('a')}{' '}
            <span className="font-medium text-slate-200">
              {Math.min(page * pageSize, totalCount)}
            </span>{' '}{t("de")} <span className="font-medium text-slate-200">{totalCount}</span> {t("resultados")}</p>
          <div className="flex items-center gap-2 text-sm text-slate-400">
            <span>{t("Linhas por página:")}</span>
            <select
              className="rounded border border-white/10 bg-slate-900 px-2 py-1 text-sm text-slate-200 focus:border-primary-500 focus:outline-none focus:ring-1 focus:ring-primary-500"
              value={pageSize}
              onChange={(e) => {
                onPageSizeChange(Number(e.target.value));
                onPageChange(1);
              }}
            >
              {pageSizeOptions.map((size) => (
                <option key={size} value={size}>
                  {size}
                </option>
              ))}
            </select>
          </div>
        </div>
        <div>
          <nav className="isolate inline-flex -space-x-px rounded-md shadow-sm" aria-label={t("Pagination")}>
            <Button
              variant="secondary"
              className="rounded-l-md rounded-r-none border-white/10 px-2 py-2"
              onClick={() => onPageChange(1)}
              disabled={isFirstPage}
            >
              <span className="sr-only">{t("Primeira página")}</span>
              <ChevronsLeft className="h-4 w-4" />
            </Button>
            <Button
              variant="secondary"
              className="rounded-none border-white/10 px-2 py-2"
              onClick={() => onPageChange(page - 1)}
              disabled={isFirstPage}
            >
              <span className="sr-only">{t("Página anterior")}</span>
              <ChevronLeft className="h-4 w-4" />
            </Button>
            <div className="flex items-center border-y border-white/10 bg-slate-900 px-4 py-2 text-sm font-medium text-slate-200">{t("Página")} {page} {t("de")} {Math.max(1, totalPages)}
            </div>
            <Button
              variant="secondary"
              className="rounded-none border-white/10 px-2 py-2"
              onClick={() => onPageChange(page + 1)}
              disabled={isLastPage}
            >
              <span className="sr-only">{t("Próxima página")}</span>
              <ChevronRight className="h-4 w-4" />
            </Button>
             <Button
              variant="secondary"
              className="rounded-l-none rounded-r-md border-white/10 px-2 py-2"
              onClick={() => onPageChange(totalPages)}
              disabled={isLastPage}
            >
              <span className="sr-only">{t("Última página")}</span>
              <ChevronsRight className="h-4 w-4" />
            </Button>
          </nav>
        </div>
      </div>
    </div>
  );
};
