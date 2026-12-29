import { z } from 'zod'

/** Nome de fonte ou categoria, com as regras e mensagens da API. */
export const nameSchema = z
  .string()
  .trim()
  .min(1, 'Nome é obrigatório.')
  .max(100, 'Nome deve ter no máximo 100 caracteres.')
