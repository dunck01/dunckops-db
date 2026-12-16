import { t } from './i18n';
type ApiErrorBody = Record<string, unknown>;

function getResponseData(error: unknown) {
  if (!error || typeof error !== 'object') return undefined;
  return (error as { response?: { data?: unknown } }).response?.data;
}

function toText(value: unknown) {
  return typeof value === 'string' && value.trim() ? value.trim() : undefined;
}

function getBody(error: unknown) {
  const data = getResponseData(error);
  return data && typeof data === 'object' && !Array.isArray(data) ? data as ApiErrorBody : undefined;
}

function validationMessagesFromErrors(errors: unknown) {
  if (!errors || typeof errors !== 'object') return [] as string[];

  if (Array.isArray(errors)) {
    return errors.map(toText).filter(Boolean) as string[];
  }

  return Object.values(errors as Record<string, unknown>).flatMap((value) => {
    if (Array.isArray(value)) return value.map(toText).filter(Boolean) as string[];
    const message = toText(value);
    return message ? [message] : [];
  });
}

export function getApiValidationMessages(error: unknown) {
  const body = getBody(error);
  return validationMessagesFromErrors(body?.errors);
}

export function getApiErrorCode(error: unknown) {
  const body = getBody(error);
  return toText(body?.code);
}

export function getApiErrorDetails<T = unknown>(error: unknown) {
  const body = getBody(error);
  return (body?.details as T | undefined) ?? undefined;
}

export function getApiErrorMessage(error: unknown, fallback = t("Não foi possível concluir a operação.")) {
  const data = getResponseData(error);

  if (typeof data === 'string' && data.trim()) return data.trim();

  const body = getBody(error);

  if (body) {
    const codeMessages: Record<string, string> = {
      'auth.invalid_credentials': t("Email ou senha incorretos."),
      'auth.account_locked': t("Conta temporariamente bloqueada. Tente novamente mais tarde."),
      'auth.invalid_mfa_code': t("Código de autenticação inválido."),
    };
    const code = toText(body.code);
    if (code && Object.hasOwn(codeMessages, code)) return codeMessages[code];
    const validationMessages = validationMessagesFromErrors(body.errors);
    const detail = toText(body.detail);
    const message = toText(body.message) || toText(body.error) || detail || toText(body.title);

    if (validationMessages.length && (code === 'validation.failed' || !message || message === 'Um ou mais campos estão inválidos.')) {
      return validationMessages[0];
    }

    if (message) return message;
  }

  if (error && typeof error === 'object') {
    const status = (error as { response?: { status?: number } }).response?.status;
    if (status === 401) return t('Sua sessão expirou. Faça login novamente.');
    if (status === 403) return t('Acesso negado');
    if (status === 429) return t('Muitas solicitações. Aguarde e tente novamente.');
    if (status && status >= 500) return t('Serviço temporariamente indisponível. Tente novamente.');
    const code = (error as { code?: string }).code;
    if (code === 'ERR_NETWORK') return t('Não foi possível conectar ao servidor. Verifique sua conexão.');
    if (code === 'ECONNABORTED' || code === 'ETIMEDOUT') return t('Tempo limite da operação excedido. Tente novamente.');
    if (code === 'ERR_CANCELED') return t('Operação cancelada.');
    const message = toText((error as { message?: unknown }).message);
    if (message) return message;
  }

  return fallback;
}
