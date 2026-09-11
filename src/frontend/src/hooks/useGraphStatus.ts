import { useCallback, useEffect, useState } from 'react'
import { apiGet } from '../utils/apiClient'

export type GraphState = 'ready' | 'building' | 'error' | 'absent'

interface GraphStatusResponse {
  exists: boolean
  nodeCount: number
  edgeCount: number
  status: string
}

export function useGraphStatus(workspaceId: number | null, graphEventTick: number): GraphState {
  const [state, setState] = useState<GraphState>('absent')

  const refresh = useCallback(async () => {
    if (!workspaceId) {
      setState('absent')
      return
    }
    try {
      const res = await apiGet<GraphStatusResponse>(`/graph/status/${workspaceId}`)
      if (!res || !res.exists) {
        setState('absent')
      } else if (res.status === 'ready') {
        setState('ready')
      } else {
        setState('error')
      }
    } catch {
      setState('error')
    }
  }, [workspaceId])

  useEffect(() => {
    refresh().catch(() => {})
  }, [refresh, graphEventTick])

  return state
}
