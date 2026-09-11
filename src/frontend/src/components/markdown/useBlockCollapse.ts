import { useCallback, useEffect, useState, type MouseEvent } from 'react'

export function useBlockCollapse(isStreaming = false): {
  collapsed: boolean
  toggleCollapsed: () => void
  expand: () => void
} {
  const [collapsed, setCollapsed] = useState(!isStreaming)

  useEffect(() => {
    if (isStreaming) setCollapsed(false)
  }, [isStreaming])

  const toggleCollapsed = useCallback(() => {
    setCollapsed((c) => !c)
  }, [])

  const expand = useCallback(() => {
    setCollapsed(false)
  }, [])

  return { collapsed, toggleCollapsed, expand }
}

export function handleCollapsibleHeaderClick(e: MouseEvent, toggle: () => void): void {
  if ((e.target as HTMLElement).closest('button, a, input, textarea, select')) return
  toggle()
}
