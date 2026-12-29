import { useMutation, useQueryClient } from '@tanstack/react-query'
import { KeyRound, LogOut, UserRound } from 'lucide-react'
import { Link } from 'react-router'
import { toast } from 'sonner'

import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu'
import { Spinner } from '@/components/ui/spinner'
import { errorMessage } from '@/services/api'

import { signOut, useCurrentUser } from './session'

export function UserMenu() {
  const client = useQueryClient()
  const user = useCurrentUser()
  const { mutate, isPending } = useMutation({
    mutationFn: () => signOut(client),
    onError: (error) => toast.error('Não foi possível sair.', { description: errorMessage(error) }),
  })

  if (!user) return null
  if (isPending) return <Spinner label="Saindo" />

  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        aria-label={`Conta de ${user.name}`}
        className="flex size-control-sm shrink-0 items-center justify-center rounded-full border bg-surface-elevated text-foreground-secondary transition-colors hover:bg-surface-hover hover:text-foreground"
      >
        <UserRound className="size-5" aria-hidden />
      </DropdownMenuTrigger>
      <DropdownMenuContent className="max-w-72">
        <DropdownMenuLabel>
          <p className="truncate font-medium">{user.name}</p>
          <p className="truncate text-foreground-secondary">{user.email}</p>
        </DropdownMenuLabel>
        <DropdownMenuSeparator />
        <DropdownMenuItem asChild>
          <Link to="/conta/senha">
            <KeyRound aria-hidden />
            Alterar senha
          </Link>
        </DropdownMenuItem>
        <DropdownMenuItem onSelect={() => mutate()}>
          <LogOut aria-hidden />
          Sair
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  )
}
