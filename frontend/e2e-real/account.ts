import { expect, type Page } from '@playwright/test'

/** Caixa de entrada do Mailpit, que recebe os e-mails que a API envia em desenvolvimento. */
const MAILPIT = process.env.MAILPIT_URL ?? 'http://127.0.0.1:8025'

export const PASSWORD = 'Uma.Senha-Forte9'

export interface Account {
  name: string
  email: string
}

let created = 0

export function newAccount(name: string): Account {
  created += 1
  return { name, email: `e2e-${Date.now()}-${process.pid}-${created}@example.com` }
}

/** Espera chegar o e-mail de número `count` com o assunto e devolve o texto dele. */
export async function readEmail(page: Page, { email }: Account, subject: string, count = 1) {
  const query = encodeURIComponent(`to:"${email}" subject:"${subject}"`)
  let id = ''
  await expect
    .poll(
      async () => {
        const response = await page.request.get(`${MAILPIT}/api/v1/search?query=${query}`)
        const { messages } = (await response.json()) as { messages: { ID: string }[] }
        id = messages[0]?.ID ?? ''
        return messages.length
      },
      { timeout: 30_000 },
    )
    .toBeGreaterThanOrEqual(count)

  const response = await page.request.get(`${MAILPIT}/api/v1/message/${id}`)
  return ((await response.json()) as { Text: string }).Text
}

export async function readCode(page: Page, account: Account, subject: string, count = 1) {
  const code = /\b\d{6}\b/.exec(await readEmail(page, account, subject, count))?.[0]
  if (!code) throw new Error(`E-mail "${subject}" sem código.`)
  return code
}

export const CONFIRMATION = 'Confirme seu e-mail'
export const LOGIN_CODE = 'Seu código de acesso'

export async function register(page: Page, account: Account) {
  await page.goto('/cadastro')
  await page.getByLabel('Nome').fill(account.name)
  await page.getByLabel('E-mail').fill(account.email)
  await page.getByLabel('Senha', { exact: true }).fill(PASSWORD)
  await page.getByRole('button', { name: 'Criar conta' }).click()

  await expect(page.getByRole('heading', { name: 'Confirmar e-mail' })).toBeVisible()
  await page.getByLabel('Código de 6 dígitos').fill(await readCode(page, account, CONFIRMATION))
  await page.getByRole('button', { name: 'Confirmar e-mail' }).click()
  await expect(page.getByText('E-mail confirmado. Agora é só entrar.')).toBeVisible()
}

/** `loginNumber`: quantos códigos de acesso esta conta já terá recebido depois deste login. */
export async function login(page: Page, account: Account, { loginNumber = 1, password = PASSWORD } = {}) {
  await page.getByLabel('E-mail').fill(account.email)
  await page.getByLabel('Senha', { exact: true }).fill(password)
  await page.getByRole('button', { name: 'Entrar' }).click()

  await expect(page.getByRole('heading', { name: 'Confirme que é você' })).toBeVisible()
  await page.getByLabel('Código de 6 dígitos').fill(await readCode(page, account, LOGIN_CODE, loginNumber))
  await page.getByRole('button', { name: 'Confirmar e entrar' }).click()
  await expect(page.getByRole('button', { name: `Conta de ${account.name}` })).toBeVisible()
}

export async function logout(page: Page, account: Account) {
  await page.getByRole('button', { name: `Conta de ${account.name}` }).click()
  await page.getByRole('menuitem', { name: 'Sair' }).click()
  await expect(page.getByRole('heading', { name: 'Entrar' })).toBeVisible()
}
