const AMOUNT = /^(\d{1,3}(\.\d{3})+|\d+)(,\d{1,2})?$/
const TOO_MANY_DECIMALS = /^[\d.]+,\d{3,}$/

/** Maior valor aceito pela API (`Transaction.MaxAmount`). */
const MAX_AMOUNT = 999_999_999_999.99

type ParsedAmount = { value: number; problem?: undefined } | { value?: undefined; problem: string }

/**
 * Lê um valor digitado no formato brasileiro ("1.234,56"). Só troca os separadores e converte o texto uma vez: não há
 * conta com ponto flutuante, e o número enviado tem exatamente os centavos digitados. Texto ambíguo, como "12.50", é
 * recusado em vez de adivinhado.
 */
export function parseAmount(text: string): ParsedAmount {
  const typed = text.replace(/^\s*R\$/, '').replace(/\s/g, '')

  if (typed === '') return { problem: 'Valor é obrigatório.' }
  if (TOO_MANY_DECIMALS.test(typed)) return { problem: 'O valor deve ter no máximo 2 casas decimais.' }
  if (typed.startsWith('-')) return { problem: 'O valor deve ser maior que zero.' }
  if (!AMOUNT.test(typed)) return { problem: 'Use o formato 1.234,56.' }

  const value = Number(typed.replaceAll('.', '').replace(',', '.'))
  if (value === 0) return { problem: 'O valor deve ser maior que zero.' }
  if (value > MAX_AMOUNT) return { problem: 'Valor fora do limite permitido.' }
  return { value }
}

const inputFormatter = new Intl.NumberFormat('pt-BR', { minimumFractionDigits: 2, maximumFractionDigits: 2 })

/** Valor da API no formato do campo: 1234.5 → "1.234,50". */
export function toAmountInput(value: number) {
  return inputFormatter.format(value)
}
