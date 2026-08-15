import { useEffect, useRef } from 'react'
import { encode, decode } from '@msgpack/msgpack'

export type NotificationHandlers = Record<string, (data?: unknown) => void>

export function useNotificationSocket(
  workspaceId: number | null,
  workspacePath: string | null,
  handlers: NotificationHandlers
): void {
  const handlersRef = useRef(handlers)
  handlersRef.current = handlers

  useEffect(() => {
    if (!workspaceId) return

    let ws: WebSocket | null = null
    let reconnectTimeout: ReturnType<typeof setTimeout> | null = null
    let reconnectDelay = 1000
    let disposed = false

    const checkBackend = (): Promise<boolean> => {
      return new Promise((resolve) => {
        const xhr = new XMLHttpRequest()
        xhr.open('HEAD', '/api/hello', true)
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

      const wsProtocol = window.location.protocol === 'https:' ? 'wss:' : 'ws:'
      ws = new WebSocket(`${wsProtocol}//${window.location.host}/api/ws`)
      ws.binaryType = 'arraybuffer'

      ws.onopen = () => {
        reconnectDelay = 1000
        ws?.send(encode({ workspacePath }))
      }

      ws.onmessage = (event: MessageEvent) => {
        try {
          const data = decode(event.data as ArrayBuffer) as Record<string, unknown>
          const type = (data.type ?? data.Type) as string | undefined
          if (type && handlersRef.current[type]) {
            handlersRef.current[type](data)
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
  }, [workspaceId, workspacePath])
}