import { useRef } from 'react'
import { useNotificationSocket } from './useNotificationSocket'

export function useFileWatcher(
  workspaceId: number | null,
  onChange: () => void
): void {
  const onChangeRef = useRef(onChange)
  onChangeRef.current = onChange

  useNotificationSocket(workspaceId, {
    file_changed: () => onChangeRef.current(),
  })
}