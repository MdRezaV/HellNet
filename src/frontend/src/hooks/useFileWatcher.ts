import { useRef } from 'react'
import { useRealtimeNotifications } from './useRealtimeNotifications'

export function useFileWatcher(
  workspaceId: number | null,
  onChange: () => void
): void {
  const onChangeRef = useRef(onChange)
  onChangeRef.current = onChange

  useRealtimeNotifications(workspaceId, {
    onFileTreeRefresh: () => onChangeRef.current(),
  })
}