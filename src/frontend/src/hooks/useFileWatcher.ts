import { useRef } from 'react'
import { useRealtimeNotifications } from './useRealtimeNotifications'

export function useFileWatcher(
  workspaceId: number | null,
  workspacePath: string | null,
  onChange: () => void
): void {
  const onChangeRef = useRef(onChange)
  onChangeRef.current = onChange

  useRealtimeNotifications(workspaceId, workspacePath, {
    onFileTreeRefresh: () => onChangeRef.current(),
  })
}