import { createContext, useCallback, useContext, useEffect, useRef, useState } from 'react'

export type ApplyBlockStatus = 'idle' | 'applied' | 'error' | 'notFound'

export interface ApplyBlockInfo {
  apply: () => Promise<void>
  unapply?: () => Promise<void>
  clear?: () => Promise<void>
  markApplied?: () => Promise<void>
  status: ApplyBlockStatus
}

function hashString(str: string): string {
  let hash = 0
  for (let i = 0; i < str.length; i++) {
    const char = str.charCodeAt(i)
    hash = (hash << 5) - hash + char
    hash |= 0
  }
  return Math.abs(hash).toString(36)
}

export interface ApplyAllContextValue {
  register: (id: string, apply: () => Promise<void>, unapply?: () => Promise<void>, clear?: () => Promise<void>, markApplied?: () => Promise<void>) => void
  unregister: (id: string) => void
  setStatus: (id: string, status: ApplyBlockStatus) => void
  blocks: Map<string, ApplyBlockInfo>
}

export const ApplyAllContext = createContext<ApplyAllContextValue | null>(null)

export function useApplyAllContext(): ApplyAllContextValue | null {
  return useContext(ApplyAllContext)
}

export type RunBlockStatus = 'idle' | 'running' | 'done' | 'error'

export interface RunBlockInfo {
  run: () => Promise<void>
  status: RunBlockStatus
}

export interface RunnableContextValue {
  register: (id: string, run: () => Promise<void>) => void
  unregister: (id: string) => void
  setStatus: (id: string, status: RunBlockStatus) => void
  blocks: Map<string, RunBlockInfo>
}

export const RunnableContext = createContext<RunnableContextValue | null>(null)

export function useRunnableContext(): RunnableContextValue | null {
  return useContext(RunnableContext)
}

let runIdCounter = 0

export function useRunRegistration(
  runFn: () => Promise<void>,
  stableKey?: string,
  enabled = true
): () => Promise<void> {
  const ctx = useRunnableContext()
  const [stableId] = useState(() =>
    stableKey ? `run-stable-${hashString(stableKey)}` : `run-${++runIdCounter}`
  )
  const runRef = useRef(runFn)
  const ctxRef = useRef(ctx)
  const enabledRef = useRef(enabled)

  useEffect(() => {
    runRef.current = runFn
  }, [runFn])

  useEffect(() => {
    ctxRef.current = ctx
  }, [ctx])

  useEffect(() => {
    enabledRef.current = enabled
  }, [enabled])

  const wrappedRun = useCallback(async (): Promise<void> => {
    const currentCtx = ctxRef.current
    if (enabledRef.current && currentCtx) {
      currentCtx.setStatus(stableId, 'running')
    }
    try {
      await runRef.current()
      if (enabledRef.current && currentCtx) {
        currentCtx.setStatus(stableId, 'done')
      }
    } catch {
      if (enabledRef.current && currentCtx) {
        currentCtx.setStatus(stableId, 'error')
      }
    }
  }, [stableId])

  useEffect(() => {
    if (!enabled) return
    const currentCtx = ctxRef.current
    if (!currentCtx) return
    currentCtx.register(stableId, wrappedRun)
  }, [stableId, enabled, wrappedRun])

  return wrappedRun
}

let applyIdCounter = 0

export function useApplyRegistration(
  applyFn: () => Promise<void>,
  status: ApplyBlockStatus,
  unapplyFn?: () => Promise<void>,
  stableKey?: string,
  clearFn?: () => Promise<void>,
  markAppliedFn?: () => Promise<void>
): ApplyBlockStatus {
  const ctx = useApplyAllContext()
  const [stableId] = useState(() =>
    stableKey ? `stable-${hashString(stableKey)}` : `apply-${++applyIdCounter}`
  )
  const applyRef = useRef(applyFn)
  const unapplyRef = useRef(unapplyFn)
  const clearRef = useRef(clearFn)
  const markAppliedRef = useRef(markAppliedFn)
  const ctxRef = useRef(ctx)

  useEffect(() => {
    applyRef.current = applyFn
  }, [applyFn])

  useEffect(() => {
    unapplyRef.current = unapplyFn
  }, [unapplyFn])

  useEffect(() => {
    clearRef.current = clearFn
  }, [clearFn])

  useEffect(() => {
    markAppliedRef.current = markAppliedFn
  }, [markAppliedFn])

  useEffect(() => {
    ctxRef.current = ctx
  }, [ctx])

  useEffect(() => {
    const currentCtx = ctxRef.current
    if (!currentCtx) return
    const id = stableId
    const wrappedApply = async (): Promise<void> => {
      try {
        await applyRef.current()
        currentCtx.setStatus(id, 'applied')
      } catch {
        currentCtx.setStatus(id, 'error')
      }
    }
    const wrappedUnapply = unapplyRef.current
      ? async (): Promise<void> => {
          try {
            await unapplyRef.current!()
            currentCtx.setStatus(id, 'idle')
          } catch {
            currentCtx.setStatus(id, 'error')
          }
        }
      : undefined
    const wrappedClear = clearRef.current
      ? async (): Promise<void> => {
          try {
            await clearRef.current!()
            currentCtx.setStatus(id, 'idle')
          } catch {
            currentCtx.setStatus(id, 'error')
          }
        }
      : undefined
    const wrappedMarkApplied = markAppliedRef.current
      ? async (): Promise<void> => {
          try {
            await markAppliedRef.current!()
            currentCtx.setStatus(id, 'applied')
          } catch {
            currentCtx.setStatus(id, 'error')
          }
        }
      : undefined
    currentCtx.register(id, wrappedApply, wrappedUnapply, wrappedClear, wrappedMarkApplied)
    // Don't unregister on unmount — registrations persist so ApplyAllBar
    // can track off-screen blocks. Remounting with the same stableKey
    // updates the functions without creating duplicates.
  }, [stableId])

  useEffect(() => {
    if (!ctxRef.current) return
    ctxRef.current.setStatus(stableId, status)
  }, [status, stableId])

  return ctx?.blocks.get(stableId)?.status ?? status
}
