import { expect, it } from 'vitest'

import { fromDateInput, toDateInput } from './date-input'

/** Digita um caractere por vez, como no campo, e devolve o que ele mostra e o que ele entrega. */
function type(text: string) {
  let value = ''
  for (const character of text) {
    const shown = toDateInput(value)
    value = fromDateInput(shown + character, shown)
  }
  return { shown: toDateInput(value), value }
}

it.each([
  ['com dois dígitos por parte', '29122026', '29/12/2026', '2026-12-29'],
  ['com as barras', '29/12/2026', '29/12/2026', '2026-12-29'],
  ['no último dia do mês', '30042026', '30/04/2026', '2026-04-30'],
  ['em 29 de fevereiro de ano bissexto', '29022028', '29/02/2028', '2028-02-29'],
  ['no último dia do ano', '31122026', '31/12/2026', '2026-12-31'],
  ['no primeiro dia do ano', '01012027', '01/01/2027', '2027-01-01'],
])('digitada %s: mostra dd/mm/aaaa e entrega aaaa-mm-dd', (_, typed, shown, value) => {
  expect(type(typed)).toEqual({ shown, value })
})

it.each([
  ['31022026', '31/02/2026'],
  ['29022026', '29/02/2026'],
  ['12292026', '12/29/2026'],
  ['2912', '29/12'],
])('%s não é data: fica como foi digitado, para o formulário recusar', (typed, shown) => {
  expect(type(typed)).toEqual({ shown, value: shown })
})

it('aceita colar nos dois formatos', () => {
  expect(fromDateInput('29/12/2026')).toBe('2026-12-29')
  expect(fromDateInput(' 2026-12-29 ')).toBe('2026-12-29')
})

it('apagar não recoloca a barra, e corrigir o meio não embaralha o resto', () => {
  expect(fromDateInput('29/12/202', '29/12/2026')).toBe('29/12/202')
  expect(fromDateInput('29/', '29/1')).toBe('29/')
  expect(fromDateInput('2/12/2026', '29/12/2026')).toBe('2/12/2026')
  expect(fromDateInput('28/12/2026', '2/12/2026')).toBe('2026-12-28')
})

it('ignora letras e o que passa do tamanho', () => {
  expect(type('a29b12c20269').value).toBe('2026-12-29')
})
