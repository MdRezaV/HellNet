import { encode, decode } from '@msgpack/msgpack'

function toCamelCase(str: string): string {
  if (str.length === 0) return str
  return str.charAt(0).toLowerCase() + str.slice(1)
}

function deepCamelCase(obj: unknown): unknown {
  if (Array.isArray(obj)) {
    return obj.map(deepCamelCase)
  }
  if (obj !== null && typeof obj === 'object') {
    const result: Record<string, unknown> = {}
    for (const [key, value] of Object.entries(obj)) {
      result[toCamelCase(key)] = deepCamelCase(value)
    }
    return result
  }
  return obj
}

export async function apiPost<T>(endpoint: string, body: unknown): Promise<T> {
  const response = await fetch(`/api${endpoint}`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/x-msgpack' },
    body: encode(body)
  })
  if (!response.ok) {
    throw new Error(`API POST ${endpoint} failed: ${response.status} ${response.statusText}`)
  }
  const buffer = await response.arrayBuffer()
  return deepCamelCase(decode(buffer)) as T
}

export async function apiGet<T>(endpoint: string, signal?: AbortSignal): Promise<T> {
  const response = await fetch(`/api${endpoint}`, { signal })
  if (!response.ok) {
    throw new Error(`API GET ${endpoint} failed: ${response.status} ${response.statusText}`)
  }
  const buffer = await response.arrayBuffer()
  return deepCamelCase(decode(buffer)) as T
}

export async function apiDelete<T>(endpoint: string): Promise<T> {
  const response = await fetch(`/api${endpoint}`, { method: 'DELETE' })
  if (!response.ok) {
    throw new Error(`API DELETE ${endpoint} failed: ${response.status} ${response.statusText}`)
  }
  const buffer = await response.arrayBuffer()
  return deepCamelCase(decode(buffer)) as T
}

export async function verifyContextBlocks(contextId: number, workspaceId: number): Promise<void> {
  await apiPost('/block/verify-context', { ContextId: contextId, WorkspaceId: workspaceId })
}