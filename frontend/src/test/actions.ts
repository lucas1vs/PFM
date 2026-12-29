import { screen, within } from '@testing-library/react'
import type { UserEvent } from '@testing-library/user-event'

/** Escolhe uma opção num campo de lista. */
export async function choose(user: UserEvent, field: string, option: string) {
  await user.click(await screen.findByRole('combobox', { name: field }))
  await user.click(await screen.findByRole('option', { name: option }))
}

/** Abre um menu e escolhe um item. */
export async function pick(user: UserEvent, menu: string, item: string) {
  await user.click(await screen.findByRole('button', { name: menu }))
  await user.click(await screen.findByRole('menuitem', { name: item }))
}

export const dialog = () => within(screen.getByRole('dialog'))

/** Texto do elemento com os espaços normais: o `Intl` separa "R$" do valor com um espaço inquebrável. */
export const textOf = (element: HTMLElement) => element.textContent.replaceAll('\u00a0', ' ')
