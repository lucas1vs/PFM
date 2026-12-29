import { useEffect, useState } from 'react'
import { toast } from 'sonner'

import { errorMessage } from '@/services/api'

/**
 * A API só envia um código por minuto para cada usuário, e responde igual quando não envia. Sem esta espera, quem
 * clicasse antes ficaria aguardando um e-mail que não sai.
 */
const RESEND_WAIT_SECONDS = 60

/** Envio de outro código, com a espera entre dois envios. `send` devolve `null` se não houve o que enviar. */
export function useResend(send: () => Promise<{ message: string } | null>, { alreadySent }: { alreadySent: boolean }) {
  const [secondsLeft, setSecondsLeft] = useState(alreadySent ? RESEND_WAIT_SECONDS : 0)
  const [isSending, setIsSending] = useState(false)
  const isWaiting = secondsLeft > 0

  useEffect(() => {
    if (!isWaiting) return
    const timer = setInterval(() => setSecondsLeft((seconds) => seconds - 1), 1000)
    return () => clearInterval(timer)
  }, [isWaiting])

  async function resend() {
    setIsSending(true)
    try {
      const sent = await send()
      if (!sent) return
      setSecondsLeft(RESEND_WAIT_SECONDS)
      toast.success(sent.message)
    } catch (error) {
      toast.error(errorMessage(error))
    } finally {
      setIsSending(false)
    }
  }

  return { resend, isSending, secondsLeft }
}
