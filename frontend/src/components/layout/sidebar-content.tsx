import { useId } from 'react'

import { Logo } from './logo'
import { NavItem } from './nav-item'
import { designSystemGroup, navigation, type NavigationGroup } from './navigation'

interface SidebarContentProps {
  showDesignSystem: boolean
  onNavigate?: () => void
}

/** Conteúdo do menu, igual na barra lateral fixa e na gaveta do celular. */
export function SidebarContent({ showDesignSystem, onNavigate }: SidebarContentProps) {
  const groups = showDesignSystem ? [...navigation, designSystemGroup] : navigation

  return (
    <div className="flex h-full flex-col">
      <div className="flex h-header shrink-0 items-center border-b px-5">
        <Logo />
      </div>
      <nav aria-label="Principal" className="flex-1 space-y-6 overflow-y-auto px-3 py-5">
        {groups.map((group) => (
          <NavGroup key={group.label} group={group} onNavigate={onNavigate} />
        ))}
      </nav>
    </div>
  )
}

function NavGroup({ group, onNavigate }: { group: NavigationGroup; onNavigate?: () => void }) {
  const labelId = useId()

  return (
    <div>
      <p id={labelId} className="mb-2 px-3 text-xs font-medium text-foreground-secondary">
        {group.label}
      </p>
      <ul aria-labelledby={labelId} className="space-y-1">
        {group.items.map((item) => (
          <li key={item.label}>
            <NavItem item={item} onNavigate={onNavigate} />
          </li>
        ))}
      </ul>
    </div>
  )
}
