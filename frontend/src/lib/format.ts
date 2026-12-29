const currencyFormatter = new Intl.NumberFormat('pt-BR', { style: 'currency', currency: 'BRL' })

/** Valor em reais: 1234.5 → "R$ 1.234,50". Só formata; cálculo de valor é sempre da API. */
export function formatCurrency(value: number) {
  return currencyFormatter.format(value)
}

/** Data de lançamento: "2026-12-29" → "29/12/2026". Só texto: passar por `Date` poderia mudar o dia pelo fuso. */
export function formatDate(date: string) {
  return date.split('-').reverse().join('/')
}
