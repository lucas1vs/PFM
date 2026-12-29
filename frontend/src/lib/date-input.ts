import { isDate } from './dates'
import { formatDate } from './format'

export const INVALID_DATE_MESSAGE = 'Informe uma data válida, no formato dd/mm/aaaa.'

/**
 * O campo de data mostra "29/12/2026" e entrega "2026-12-29", o formato da API. Enquanto o texto não é uma data, ele é
 * entregue como foi digitado, para a validação do formulário recusar.
 */
export function toDateInput(value: string) {
  return isDate(value) ? formatDate(value) : value
}

/** `typed` é o novo conteúdo do campo; `previous`, o que ele mostrava antes. */
export function fromDateInput(typed: string, previous = '') {
  if (isDate(typed.trim())) return typed.trim()

  const text = typed.replace(/[^\d/]/g, '')
  // As barras só entram sozinhas em quem escreve no fim: corrigir o meio não embaralha o resto.
  const isAppending = text.length > previous.length && text.startsWith(previous)
  const withSlashes = isAppending ? text.replace(/^(\d{2})(\d)/, '$1/$2').replace(/^(\d{2}\/\d{2})(\d)/, '$1/$2') : text
  const complete = withSlashes.slice(0, 10)

  const date = complete.split('/').reverse().join('-')
  return isDate(date) ? date : complete
}
