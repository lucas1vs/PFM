import { Outlet, useNavigation } from 'react-router'

import { Spinner } from '@/components/ui/spinner'

/**
 * A página da rota. O código de cada página só é baixado na primeira visita: enquanto isso, o clique já tem resposta, e
 * o menu e o cabeçalho continuam no lugar.
 */
export function PageOutlet() {
  const { state } = useNavigation()
  return state === 'loading' ? <Spinner label="Carregando a página" className="mx-auto my-12" /> : <Outlet />
}
