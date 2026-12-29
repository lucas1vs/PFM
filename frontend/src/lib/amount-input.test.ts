import { expect, it } from 'vitest'

import { parseAmount, toAmountInput } from './amount-input'

it.each([
  ['1234,56', 1234.56],
  ['1.234,56', 1234.56],
  ['R$ 1.234,5', 1234.5],
  [' 0,01 ', 0.01],
  ['0,1', 0.1],
  ['1000', 1000],
  ['1.000', 1000],
  ['4,35', 4.35],
  ['999.999.999.999,99', 999_999_999_999.99],
])('lê "%s" como %d, com os centavos exatos', (text, expected) => {
  expect(parseAmount(text)).toEqual({ value: expected })
})

it.each([
  ['', 'Valor é obrigatório.'],
  ['  ', 'Valor é obrigatório.'],
  ['0', 'O valor deve ser maior que zero.'],
  ['0,00', 'O valor deve ser maior que zero.'],
  ['-10', 'O valor deve ser maior que zero.'],
  ['10,999', 'O valor deve ter no máximo 2 casas decimais.'],
  ['1.000.000.000.000', 'Valor fora do limite permitido.'],
  // Ponto decimal: 12,50 ou 1.250? Não se adivinha.
  ['12.50', 'Use o formato 1.234,56.'],
  ['1,234.56', 'Use o formato 1.234,56.'],
  ['1e5', 'Use o formato 1.234,56.'],
  ['dez', 'Use o formato 1.234,56.'],
])('recusa "%s"', (text, problem) => {
  expect(parseAmount(text)).toEqual({ problem })
})

it.each([1234.5, 0.01, 999_999_999_999.99])('o valor %d da API volta igual pelo campo', (value) => {
  expect(parseAmount(toAmountInput(value))).toEqual({ value })
})
