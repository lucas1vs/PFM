/** O "hoje" das regras da API é o de Brasília (`BrasiliaTime`), qualquer que seja o fuso do computador. */
const brasiliaDate = new Intl.DateTimeFormat('en-CA', {
  timeZone: 'America/Sao_Paulo',
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
})

/** Datas de lançamento são texto "AAAA-MM-DD", como na API: comparar os textos é comparar as datas. */
export function today() {
  return brasiliaDate.format(new Date())
}

/** Primeiro e último dia do mês da data. */
export function monthOf(date: string) {
  const [year = 0, month = 0] = date.split('-').map(Number)
  const lastDay = new Date(Date.UTC(year, month, 0)).getUTCDate()
  const prefix = date.slice(0, 7)
  return { from: `${prefix}-01`, to: `${prefix}-${lastDay}` }
}

/** Quantidade de dias do período, contando o primeiro e o último. */
export function daysBetween(from: string, to: string) {
  return (Date.parse(to) - Date.parse(from)) / 86_400_000 + 1
}
