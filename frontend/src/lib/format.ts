const currencyFormatter = new Intl.NumberFormat('pt-BR', { style: 'currency', currency: 'BRL' })

/** Valor em reais: 1234.5 → "R$ 1.234,50". Só formata; cálculo de valor é sempre da API. */
export function formatCurrency(value: number) {
  return currencyFormatter.format(value)
}
