const currencyFormatter = new Intl.NumberFormat('pt-BR', { style: 'currency', currency: 'BRL' })

/** Valor em reais: 1234.5 → "R$ 1.234,50". Só formata; cálculo de valor é sempre da API. */
export function formatCurrency(value: number) {
  return currencyFormatter.format(value)
}

const brasiliaDay = new Intl.DateTimeFormat('pt-BR', {
  timeZone: 'America/Sao_Paulo',
  day: '2-digit',
  month: '2-digit',
  year: 'numeric',
})

/** Dia, em Brasília, de um instante com fuso: "2026-12-30T01:00:00+00:00" → "29/12/2026". */
export function formatInstantDay(instant: string) {
  return brasiliaDay.format(new Date(instant))
}

/** Data de lançamento: "2026-12-29" → "29/12/2026". Só texto: passar por `Date` poderia mudar o dia pelo fuso. */
export function formatDate(date: string) {
  return date.split('-').reverse().join('/')
}
