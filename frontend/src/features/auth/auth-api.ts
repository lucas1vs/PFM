import { z } from 'zod'

import { api, ApiError } from '@/services/api'

const userSchema = z.object({ id: z.guid(), email: z.string(), name: z.string() })
const messageSchema = z.object({ message: z.string() })
const loginCodeSchema = z.object({ requiresCode: z.literal(true), message: z.string() })

export type User = z.infer<typeof userSchema>

/** Quem está logado, segundo a API; `null` sem sessão. É a única prova de login que o frontend aceita. */
export async function fetchCurrentUser(signal?: AbortSignal): Promise<User | null> {
  try {
    return await api.get('/auth/me', { schema: userSchema, signal })
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) return null
    throw error
  }
}

export const register = (body: { name: string; email: string; password: string }) =>
  api.post('/auth/register', { body, schema: messageSchema })

export const confirmEmail = (body: { email: string; code: string }) => api.post('/auth/confirm-email', { body })

export const resendConfirmation = (email: string) =>
  api.post('/auth/confirm-email/resend', { body: { email }, schema: messageSchema })

/** Devolve a mensagem se faltar o código enviado por e-mail (`202`); `undefined` em dispositivo confiável (`204`). */
export const login = (body: { email: string; password: string }) =>
  api.post('/auth/login', { body, schema: loginCodeSchema.optional(), changesSession: true })

export const verifyLogin = (body: { code: string; rememberDevice: boolean }) =>
  api.post('/auth/login/verify', { body, changesSession: true })

export const resendLoginCode = () => api.post('/auth/login/resend', { schema: messageSchema })

export const forgotPassword = (email: string) =>
  api.post('/auth/password/forgot', { body: { email }, schema: messageSchema })

export const resetPassword = (body: { email: string; token: string; newPassword: string }) =>
  api.post('/auth/password/reset', { body })

export const changePassword = (body: { currentPassword: string; newPassword: string }) =>
  api.post('/auth/password/change', { body, changesSession: true })

export const logout = () => api.post('/auth/logout', { changesSession: true })
