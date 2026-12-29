import { ApiError } from './api-error'

const UNEXPECTED_MESSAGE = 'Ocorreu um erro inesperado. Tente novamente em instantes.'

/** Texto de qualquer falha, pronto para mostrar. No limite de tentativas (429), diz quanto falta esperar. */
export function errorMessage(error: unknown) {
  if (!(error instanceof ApiError)) return UNEXPECTED_MESSAGE
  if (error.status === 429 && error.retryAfterSeconds) {
    return `Muitas tentativas. Tente de novo em ${formatWait(error.retryAfterSeconds)}.`
  }
  return error.message
}

/**
 * A escrita falhou sem uma resposta clara da API (conexão caiu, tempo esgotado): ela pode ter sido gravada. Repetir às
 * cegas duplicaria um lançamento.
 */
export function mayHaveBeenSaved(error: unknown) {
  if (!(error instanceof ApiError)) return false
  if (error.kind === 'http') return error.status === 502 || error.status === 504
  return error.kind !== 'session-changed'
}

function formatWait(seconds: number) {
  const [amount, unit] = seconds < 60 ? [seconds, 'segundo'] : [Math.ceil(seconds / 60), 'minuto']
  return `${amount} ${unit}${amount === 1 ? '' : 's'}`
}
