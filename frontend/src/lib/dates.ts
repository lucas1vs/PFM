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

/** Se o texto é uma data "AAAA-MM-DD" que existe no calendário. */
export function isDate(text: string) {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(text)) return false
  // Conta feita toda em UTC: 30 de fevereiro viraria março, e o texto deixaria de ser igual.
  const date = new Date(`${text}T00:00:00Z`)
  return !Number.isNaN(date.getTime()) && date.toISOString().startsWith(text)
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
