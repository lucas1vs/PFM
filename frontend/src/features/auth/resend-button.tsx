import { Button } from '@/components/ui/button'

import { useResend } from './use-resend'

interface ResendButtonProps {
  send: () => Promise<{ message: string } | null>
  /** Um código acabou de ser enviado: a espera já começa contando. */
  alreadySent: boolean
}

export function ResendButton({ send, alreadySent }: ResendButtonProps) {
  const { resend, isSending, secondsLeft } = useResend(send, { alreadySent })

  return (
    <Button variant="secondary" disabled={secondsLeft > 0} loading={isSending} onClick={() => void resend()}>
      {secondsLeft > 0 ? `Enviar outro código em ${secondsLeft} s` : 'Enviar outro código'}
    </Button>
  )
}
