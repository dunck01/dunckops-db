import { t } from '../lib/i18n';
import { useCallback } from 'react';
import { useToast } from '../contexts/ToastContext';
import { getApiErrorMessage } from '../lib/apiError';

export function useApiErrorToast(defaultTitle = t("Erro")) {
  const { error: toastError } = useToast();

  return useCallback(
    (error: unknown, fallback = t("Não foi possível concluir a operação."), title = defaultTitle) => {
      toastError(title, getApiErrorMessage(error, fallback));
    },
    [defaultTitle, toastError]
  );
}
