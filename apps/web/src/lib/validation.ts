import { t } from './i18n';

export function setValidationMessage(field: HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement): void {
  field.setCustomValidity('');
  const validity = field.validity;
  if (validity.valid) return;
  const message = validity.valueMissing ? t('Este campo é obrigatório.')
    : validity.typeMismatch ? t('Informe um valor válido para este campo.')
    : validity.tooShort ? t('Valor muito curto.')
    : validity.tooLong ? t('Valor muito longo.')
    : validity.rangeUnderflow || validity.rangeOverflow ? t('Valor fora do intervalo permitido.')
    : validity.stepMismatch || validity.badInput ? t('Informe um número válido.')
    : t('Formato inválido para este campo.');
  field.setCustomValidity(message);
}
