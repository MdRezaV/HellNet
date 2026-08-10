import { encode, decode } from '@msgpack/msgpack'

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
  return decode(buffer) as T
}

export async function apiGet<T>(endpoint: string): Promise<T> {
  const response = await fetch(`/api${endpoint}`)
  if (!response.ok) {
    throw new Error(`API GET ${endpoint} failed: ${response.status} ${response.statusText}`)
  }
  const buffer = await response.arrayBuffer()
  return decode(buffer) as T
}