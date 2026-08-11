import { useEffect, useRef } from 'react'
import { encode, decode } from '@msgpack/msgpack'

export function useFileWatcher(
  workspaceId: number | null,
  onChange: () => void
): void {
  const onChangeRef = useRef(onChange)
  onChangeRef.current = onChange

  useEffect(() => {
    if (!workspaceId) return

    let ws: WebSocket | null = null
    let reconnectTimeout: ReturnType<typeof setTimeout> | null = null
    let reconnectDelay = 1000
    let disposed = false

    // Use XHR instead of fetch to avoid console errors when backend is down
    const checkBackend = (): Promise<boolean> => {
      return new Promise((resolve) => {
        const xhr = new XMLHttpRequest()
        xhr.open('HEAD', 'http://localhost:5158/', true)
        xhr.timeout = 2000
        xhr.onload = () => resolve(true)
        xhr.onerror = () => resolve(false)
        xhr.ontimeout = () => resolve(false)
        xhr.send()
      })
    }

    const connect = async (): Promise<void> => {
      if (disposed) return

      const isReachable = await checkBackend()
      if (disposed || !isReachable) {
        if (disposed) return
        reconnectTimeout = setTimeout(() => {
          reconnectDelay = Math.min(reconnectDelay * 2, 10000)
          connect()
        }, reconnectDelay)
        return
      }

      ws = new WebSocket('ws://localhost:5158/api/fs/watch')
      ws.binaryType = 'arraybuffer'

      ws.onopen = () => {
        reconnectDelay = 1000
        ws?.send(encode({ WorkspaceId: workspaceId }))
      }

      ws.onmessage = (event: MessageEvent) => {
        try {
          const data = decode(event.data as ArrayBuffer) as Record<string, string>
          if (data.type === 'changed' || data.Type === 'changed') {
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
  }, [workspaceId])
}