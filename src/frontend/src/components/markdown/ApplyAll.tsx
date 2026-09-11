import { createContext, type ReactNode, useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react'
import { Check, Eraser, Play, Stamp, Undo2 } from 'lucide-react'
import {
  ApplyAllContext,
  RunnableContext,
  type ApplyBlockInfo,
  type ApplyBlockStatus,
  type RunBlockInfo,
  type RunBlockStatus,
  useApplyAllContext,
  useRunnableContext
} from '@renderer/hooks/useApplyAll'

interface FileIncludeContextValue {
  register: (path: string) => void
  unregister: (path: string) => void
  markAdded: (path: string) => void
  markNotFound: (path: string) => void
  paths: Set<string>
  addedPaths: Set<string>
  notFoundPaths: Set<string>
}

const FileIncludeContext = createContext<FileIncludeContextValue | null>(null)

// eslint-disable-next-line react-refresh/only-export-components
export function useFileIncludeContext(): FileIncludeContextValue | null {
  return useContext(FileIncludeContext)
}

export function FileIncludeProvider({ children }: { children: ReactNode }): React.JSX.Element {
  const [paths, setPaths] = useState<Set<string>>(new Set())
  const [addedPaths, setAddedPaths] = useState<Set<string>>(new Set())
  const [notFoundPaths, setNotFoundPaths] = useState<Set<string>>(new Set())

  const register = useCallback((path: string) => {
    setPaths((prev) => {
      if (prev.has(path)) return prev
      const next = new Set(prev)
      next.add(path)
      return next
    })
  }, [])

  const unregister = useCallback((path: string) => {
    setPaths((prev) => {
      if (!prev.has(path)) return prev
      const next = new Set(prev)
      next.delete(path)
      return next
    })
  }, [])

  const markAdded = useCallback((path: string) => {
    setAddedPaths((prev) => {
      if (prev.has(path)) return prev
      const next = new Set(prev)
      next.add(path)
      return next
    })
  }, [])

  const markNotFound = useCallback((path: string) => {
    setNotFoundPaths((prev) => {
      if (prev.has(path)) return prev
      const next = new Set(prev)
      next.add(path)
      return next
    })
  }, [])

  const value = useMemo(
    () => ({ paths, addedPaths, notFoundPaths, register, unregister, markAdded, markNotFound }),
    [paths, addedPaths, notFoundPaths, register, unregister, markAdded, markNotFound]
  )

  return <FileIncludeContext.Provider value={value}>{children}</FileIncludeContext.Provider>
}

export function ApplyAllProvider({ children }: { children: ReactNode }): React.JSX.Element {
  const [blocks, setBlocks] = useState<Map<string, ApplyBlockInfo>>(new Map())

  const register = useCallback(
    (id: string, apply: () => Promise<void>, unapply?: () => Promise<void>, clear?: () => Promise<void>, markApplied?: () => Promise<void>) => {
      setBlocks((prev) => {
        const next = new Map(prev)
        const existing = prev.get(id)
        next.set(id, {
          apply,
          unapply: unapply ?? existing?.unapply,
          clear: clear ?? existing?.clear,
          markApplied: markApplied ?? existing?.markApplied,
          status: existing?.status ?? 'idle'
        })
        return next
      })
    },
    []
  )

  const unregister = useCallback((id: string) => {
    setBlocks((prev) => {
      if (!prev.has(id)) return prev
      const next = new Map(prev)
      next.delete(id)
      return next
    })
  }, [])

  const setStatus = useCallback((id: string, status: ApplyBlockStatus) => {
    setBlocks((prev) => {
      const existing = prev.get(id)
      if (!existing || existing.status === status) return prev
      const next = new Map(prev)
      next.set(id, { ...existing, status })
      return next
    })
  }, [])

  const value = useMemo(
    () => ({ blocks, register, unregister, setStatus }),
    [blocks, register, unregister, setStatus]
  )

  return <ApplyAllContext.Provider value={value}>{children}</ApplyAllContext.Provider>
}

export function RunnableProvider({ children }: { children: ReactNode }): React.JSX.Element {
  const [blocks, setBlocks] = useState<Map<string, RunBlockInfo>>(new Map())

  const register = useCallback((id: string, run: () => Promise<void>) => {
    setBlocks((prev) => {
      const next = new Map(prev)
      const existing = prev.get(id)
      next.set(id, { run, status: existing?.status ?? 'idle' })
      return next
    })
  }, [])

  const unregister = useCallback((id: string) => {
    setBlocks((prev) => {
      if (!prev.has(id)) return prev
      const next = new Map(prev)
      next.delete(id)
      return next
    })
  }, [])

  const setStatus = useCallback((id: string, status: RunBlockStatus) => {
    setBlocks((prev) => {
      const existing = prev.get(id)
      if (!existing || existing.status === status) return prev
      const next = new Map(prev)
      next.set(id, { ...existing, status })
      return next
    })
  }, [])

  const value = useMemo(
    () => ({ blocks, register, unregister, setStatus }),
    [blocks, register, unregister, setStatus]
  )

  return <RunnableContext.Provider value={value}>{children}</RunnableContext.Provider>
}

export function ApplyAllBar(): React.JSX.Element | null {
  const ctx = useApplyAllContext()
  const runCtx = useRunnableContext()
  const [busy, setBusy] = useState<'idle' | 'applying' | 'unapplying'>('idle')
  const [runBusy, setRunBusy] = useState(false)

  const hasApplyBlocks = !!ctx && ctx.blocks.size > 0
  const hasRunnableBlocks = !!runCtx && runCtx.blocks.size > 0

  const blockArr = ctx ? [...ctx.blocks.values()] : []
  const idleBlocks = blockArr.filter((b) => b.status === 'idle')
  const idleCount = idleBlocks.length
  const appliedBlocks = blockArr.filter((b) => b.status === 'applied' && b.unapply)
  const appliedCount = appliedBlocks.length
  const hasWarning = blockArr.some((b) => b.status === 'notFound')
  const allApplied = blockArr.length > 0 && blockArr.every((b) => b.status === 'applied')

  const runBlockArr = runCtx ? [...runCtx.blocks.values()] : []
  const runnableBlocks = runBlockArr.filter((b) => b.status === 'idle' || b.status === 'error')
  const runnableCount = runnableBlocks.length
  const runDoneCount = runBlockArr.filter((b) => b.status === 'done').length
  const allRun = runBlockArr.length > 0 && runDoneCount === runBlockArr.length
  const hasRunError = runBlockArr.some((b) => b.status === 'error')

  const handleRunAll = useCallback(async (): Promise<void> => {
    if (runBusy || runnableCount === 0) return
    setRunBusy(true)
    try {
      for (const b of runnableBlocks) {
        await b.run()
      }
    } finally {
      setRunBusy(false)
    }
  }, [runBusy, runnableBlocks, runnableCount])

  const runStateRef = useRef({ runBusy, runnableCount })
  runStateRef.current = { runBusy, runnableCount }

  useEffect(() => {
    const listener = (e: Event): void => {
      const detail = (e as CustomEvent).detail as { handled?: boolean; pending?: number } | undefined
      if (!detail) return
      const state = runStateRef.current
      if (state.runBusy || state.runnableCount === 0) return
      detail.handled = true
      detail.pending = (detail.pending ?? 0) + 1
      void (async () => {
        try {
          await handleRunAll()
        } finally {
          window.dispatchEvent(new CustomEvent('run-all-complete'))
        }
      })()
    }
    window.addEventListener('trigger-run-all', listener)
    return () => window.removeEventListener('trigger-run-all', listener)
  }, [handleRunAll])

  if (!hasApplyBlocks && !hasRunnableBlocks) return null

  const handleApplyAll = async (): Promise<void> => {
    if (busy !== 'idle' || idleCount === 0) return
    setBusy('applying')
    try {
      for (const b of idleBlocks) {
        await b.apply()
      }
    } finally {
      setBusy('idle')
    }
  }

  const handleUnapplyAll = async (): Promise<void> => {
    if (busy !== 'idle' || appliedCount === 0) return
    setBusy('unapplying')
    try {
      for (const b of [...appliedBlocks].reverse()) {
        await b.unapply!()
      }
    } finally {
      setBusy('idle')
    }
  }

  const clearableBlocks = blockArr.filter((b) => b.status === 'applied' && b.clear)
  const clearableCount = clearableBlocks.length
  const markableBlocks = blockArr.filter((b) => b.status === 'idle' && b.markApplied)
  const markableCount = markableBlocks.length

  const handleClearAll = async (): Promise<void> => {
    if (busy !== 'idle' || clearableCount === 0) return
    setBusy('applying')
    try {
      for (const b of clearableBlocks) {
        await b.clear!()
      }
    } finally {
      setBusy('idle')
    }
  }

  const handleUnClearAll = async (): Promise<void> => {
    if (busy !== 'idle' || markableCount === 0) return
    setBusy('applying')
    try {
      for (const b of markableBlocks) {
        await b.markApplied!()
      }
    } finally {
      setBusy('idle')
    }
  }

  let variantClass = ''
  let label = `Apply All (${idleCount})`
  let applyDisabled = false

  if (allApplied) {
    variantClass = ' applied'
    label = 'All Applied'
    applyDisabled = true
  } else if (busy === 'applying') {
    label = 'Applying...'
    applyDisabled = true
  } else if (hasWarning) {
    variantClass = ' warning'
    if (idleCount === 0) {
      label = 'Not Found'
      applyDisabled = true
    }
  } else if (idleCount === 0) {
    applyDisabled = true
  }

  if (busy === 'unapplying') {
    applyDisabled = true
  }

  let unapplyLabel = `UnApply All (${appliedCount})`
  let unapplyDisabled = appliedCount === 0 || busy !== 'idle'
  if (busy === 'unapplying') {
    unapplyLabel = 'UnApplying...'
    unapplyDisabled = true
  } else if (appliedCount === 0) {
    unapplyDisabled = true
  }

  let runLabel = `Run All (${runnableCount})`
  let runVariantClass = ''
  let runDisabled = runnableCount === 0 || runBusy
  if (runBusy) {
    runLabel = 'Running...'
    runDisabled = true
  } else if (allRun) {
    runLabel = 'All Run'
    runVariantClass = ' applied'
    runDisabled = true
  } else if (hasRunError) {
    runVariantClass = ' warning'
  }

  return (
    <div className="md-apply-all-bar">
      <div className="md-apply-all-bar-left">
        {hasApplyBlocks && clearableCount > 0 && (
          <button
            type="button"
            className="md-clear-all"
            onClick={handleClearAll}
            disabled={busy !== 'idle'}
          >
            <Eraser size={12} />
            <span>Clear All ({clearableCount})</span>
          </button>
        )}
        {hasApplyBlocks && markableCount > 0 && (
          <button
            type="button"
            className="md-unclear-all"
            onClick={handleUnClearAll}
            disabled={busy !== 'idle'}
          >
            <Stamp size={12} />
            <span>Mark All Applied ({markableCount})</span>
          </button>
        )}
      </div>
      <div className="md-apply-all-bar-right">
        {hasApplyBlocks && (
          <button
            type="button"
            className="md-unapply-all"
            onClick={handleUnapplyAll}
            disabled={unapplyDisabled}
          >
            <Undo2 size={12} />
            <span>{unapplyLabel}</span>
          </button>
        )}
        {hasRunnableBlocks && (
          <button
            type="button"
            className={`md-apply-all${runVariantClass}`}
            onClick={handleRunAll}
            disabled={runDisabled}
          >
            <Play size={12} />
            <span>{runLabel}</span>
          </button>
        )}
        {hasApplyBlocks && (
          <button
            type="button"
            className={`md-apply-all${variantClass}`}
            onClick={handleApplyAll}
            disabled={applyDisabled}
          >
            <Check size={12} />
            <span>{label}</span>
          </button>
        )}
      </div>
    </div>
  )
}
