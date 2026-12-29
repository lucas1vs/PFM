import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Archive, ArchiveRestore, EllipsisVertical, Pencil } from 'lucide-react'
import { useState } from 'react'
import { toast } from 'sonner'

import { Button } from '@/components/ui/button'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { errorMessage } from '@/services/api'

import { ArchiveSourceDialog, RenameSourceDialog } from './source-dialogs'
import { allSourcesKey, unarchiveSource, type Source } from './sources-api'

/** Menu com o que se pode fazer com uma fonte. */
export function SourceActions({ source }: { source: Source }) {
  const client = useQueryClient()
  const [dialog, setDialog] = useState<'rename' | 'archive' | null>(null)
  const unarchive = useMutation({
    mutationFn: async () => {
      await unarchiveSource(source.id)
      await client.invalidateQueries({ queryKey: allSourcesKey })
    },
    onSuccess: () => toast.success(`Fonte “${source.name}” reativada.`),
    onError: (error) => toast.error(errorMessage(error)),
  })

  return (
    <>
      <DropdownMenu>
        <DropdownMenuTrigger asChild>
          <Button variant="ghost" size="icon" aria-label={`Ações de ${source.name}`} loading={unarchive.isPending}>
            {!unarchive.isPending && <EllipsisVertical aria-hidden />}
          </Button>
        </DropdownMenuTrigger>
        <DropdownMenuContent>
          <DropdownMenuItem onSelect={() => setDialog('rename')}>
            <Pencil aria-hidden />
            Renomear
          </DropdownMenuItem>
          {source.isArchived ? (
            <DropdownMenuItem onSelect={() => unarchive.mutate()}>
              <ArchiveRestore aria-hidden />
              Reativar
            </DropdownMenuItem>
          ) : (
            <DropdownMenuItem onSelect={() => setDialog('archive')}>
              <Archive aria-hidden />
              Arquivar
            </DropdownMenuItem>
          )}
        </DropdownMenuContent>
      </DropdownMenu>
      {dialog === 'rename' && <RenameSourceDialog source={source} onClose={() => setDialog(null)} />}
      {dialog === 'archive' && <ArchiveSourceDialog source={source} onClose={() => setDialog(null)} />}
    </>
  )
}
