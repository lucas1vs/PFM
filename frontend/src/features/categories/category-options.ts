import type { SelectOption, SelectOptionGroup } from '@/components/form/select-field'

import type { Category, CategoryItem, CategoryKind } from './categories-api'

export const kindLabels: Record<CategoryKind, { one: string; many: string }> = {
  Expense: { one: 'despesa', many: 'Despesas' },
  Income: { one: 'receita', many: 'Receitas' },
}

/** Opções de categoria, com cada principal seguida das subcategorias dela. */
export function categoryOptions(categories: Category[]): SelectOption[] {
  return categories.flatMap((category) => [
    toOption(category, category.name, category.isArchived),
    ...category.subcategories.map((sub) =>
      // Subcategoria de principal arquivada também não pode ser usada.
      toOption(sub, `${category.name} › ${sub.name}`, sub.isArchived || category.isArchived),
    ),
  ])
}

/** As mesmas opções, separadas em despesas e receitas. */
export function categoryOptionGroups(categories: Category[]): SelectOptionGroup[] {
  return (['Expense', 'Income'] as const).map((kind) => ({
    label: kindLabels[kind].many,
    options: categoryOptions(categories.filter((category) => category.kind === kind)),
  }))
}

/** Nome de cada categoria pelo id: "Alimentação › Mercado" nas subcategorias. */
export function categoryNames(categories: Category[]) {
  return new Map(
    categories.flatMap((category) => [
      [category.id, category.name] as const,
      ...category.subcategories.map((sub) => [sub.id, `${category.name} › ${sub.name}`] as const),
    ]),
  )
}

const toOption = ({ id }: CategoryItem, name: string, isArchived: boolean): SelectOption => ({
  value: id,
  label: isArchived ? `${name} (arquivada)` : name,
})
