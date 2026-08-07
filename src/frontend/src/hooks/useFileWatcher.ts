import { useEffect, useRef } from 'react'

export function useFileWatcher(
  workspacePath: string | null,
  onChange: () => void
): void {
  const onChangeRef = useRef(onChange)
  onChangeRef.current = onChange

  useEffect(() => {
    if (!workspacePath) return

    let ws: WebSocket | null = null
    let reconnectTimeout: ReturnType<typeof setTimeout> | null = null
    let reconnectDelay = 1000
    let disposed = false

    const connect = (): void => {
      if (disposed) return
      ws = new WebSocket('ws://localhost:5158/api/fs/watch')

      ws.onopen = () => {
        reconnectDelay = 1000
        ws?.send(JSON.stringify({ workspacePath }))
      }

      ws.onmessage = (event: MessageEvent) => {
        try {
          const data = JSON.parse(event.data as string)
          if (data.type === 'changed') {
            onChangeRef.current()
          }
        } catch {
          // ignore malformed messages
        }
      }

      ws.onclose = () => {
        if (disposed) return
        reconnectTimeout = setTimeout(() => {
          reconnectDelay = Math.min(reconnectDelay * 2, 10000)
          connect()
        }, reconnectDelay)
      }

      ws.onerror = () => {
        ws?.close()
      }
    }

    connect()

    return () => {
      disposed = true
      if (reconnectTimeout) clearTimeout(reconnectTimeout)
      if (ws) {
        ws.onclose = null
        ws.close()
      }
    }
  }, [workspacePath])
}