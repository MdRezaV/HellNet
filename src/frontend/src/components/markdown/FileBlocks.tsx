import React, { memo, useCallback, useEffect, useMemo, useState } from 'react'
import { diffLines } from 'diff'
import {
  ArrowRight,
  Check,
  CircleAlert,
  Copy,
  FileCode,
  FilePlus,
  ListChecks,
  MoveRight,
  Play,
  Plus,
  Replace,
  Search,
  Trash2,
  TriangleAlert,
  Undo2,
  X
} from 'lucide-react'
import { useCopyToClipboard } from '@/hooks/useCopyToClipboard.ts'
import { useScrollSync } from '@/hooks/useScrollSync.ts'
import { useFileContent } from '@/hooks/useFileContent.ts'
import { useWorkspace } from '../../WorkspaceContext'
import { getLanguageFromPath } from '@/utils/markdownLanguages.ts'
import {
  invalidateFileContentCache
} from '@/utils/fileApply.ts'
import { apiPost } from '@/utils/apiClient'
import { LinesDisplay, type LineHighlight } from './CodeBlocks'
import { ApplyBlockStatus, useApplyRegistration, useRunRegistration } from '@renderer/hooks/useApplyAll'
import { useFileIncludeContext } from './ApplyAll'

function useBlockVerifyState(
  blockId: number | undefined,
  initialVerifyState?: number,
  initialVerifyMessage?: string | null
): { verifyState: number | undefined; verifyMessage: string | null | undefined } {
  const [verifyState, setVerifyState] = useState(initialVerifyState)
  const [verifyMessage, setVerifyMessage] = useState(initialVerifyMessage)

  useEffect(() => {
    if (blockId == null) return
    const handler = (e: Event): void => {
      const detail = (e as CustomEvent).detail as {
        blockId?: number
        verifyState?: number
        verifyMessage?: string | null
      } | undefined
      if (!detail || detail.blockId !== blockId) return
      setVerifyState(detail.verifyState)
      setVerifyMessage(detail.verifyMessage ?? null)
    }
    window.addEventListener('block-verify-state-changed', handler)
    return () => window.removeEventListener('block-verify-state-changed', handler)
  }, [blockId])

  return { verifyState, verifyMessage }
}

function computeLineDiff(
  oldCode: string,
  newCode: string
): { oldHighlights: LineHighlight[]; newHighlights: LineHighlight[] } {
  const changes = diffLines(oldCode, newCode)
  const oldHighlights: LineHighlight[] = []
  const newHighlights: LineHighlight[] = []

  for (const part of changes) {
    const lines = part.value.split('\n')
    if (lines.length > 0 && lines[lines.length - 1] === '') {
      lines.pop()
    }
    for (let k = 0; k < lines.length; k++) {
      if (part.added) {
        newHighlights.push('added')
      } else if (part.removed) {
        oldHighlights.push('removed')
      } else {
        oldHighlights.push('unchanged')
        newHighlights.push('unchanged')
      }
    }
  }

  return { oldHighlights, newHighlights }
}

export function FileIncludeAddButton({ path }: { path: string }): React.JSX.Element {
  const [status, setStatus] = useState<'idle' | 'added' | 'notFound'>('idle')
  const includeCtx = useFileIncludeContext()
  const register = includeCtx?.register
  const unregister = includeCtx?.unregister
  const markAdded = includeCtx?.markAdded
  const markNotFound = includeCtx?.markNotFound

  useEffect(() => {
    register?.(path)
    return () => {
      unregister?.(path)
    }
  }, [path, register, unregister])

  const handleClick = useCallback(async (): Promise<void> => {
    if (includeCtx?.addedPaths.has(path)) return
    const detail: { path: string; matched?: boolean } = { path }
    const event = new CustomEvent('file-include-add', { detail })
    window.dispatchEvent(event)
    if (detail.matched) {
      setStatus('added')
      markAdded?.(path)
    } else {
      setStatus('notFound')
      markNotFound?.(path)
    }
  }, [path, includeCtx?.addedPaths, markAdded, markNotFound])

  const effectiveStatus = status === 'idle' && includeCtx?.addedPaths.has(path) ? 'added' : status

  const run = useRunRegistration(handleClick, `include:${path}`)

  let label = 'Add'
  let className = 'md-file-include-add'
  if (effectiveStatus === 'added') {
    label = 'Added'
    className += ' added'
  } else if (effectiveStatus === 'notFound') {
    label = 'Not Found'
    className += ' not-found'
  }

  return (
    <button
      type="button"
      className={className}
      title={effectiveStatus === 'notFound' ? 'File not found in workspace' : 'Add file'}
      onClick={run}
      disabled={effectiveStatus === 'added'}
    >
      {effectiveStatus === 'added' ? (
        <Check size={10} />
      ) : effectiveStatus === 'notFound' ? (
        <X size={10} />
      ) : (
        <Plus size={10} />
      )}
      <span>{label}</span>
    </button>
  )
}

function VerifyBadge({ verifyState, verifyMessage }: {
  verifyState?: number
  verifyMessage?: string | null
}): React.JSX.Element | null {
  if (verifyState !== 2) return null
  return (
    <span className="md-verify-badge invalid" title={verifyMessage || 'Verification failed'}>
      <TriangleAlert size={10} />
      <span>{verifyMessage || 'Invalid'}</span>
    </span>
  )
}

export function FilePathDisplay({ path }: { path: string }): React.JSX.Element {
  const segments = path.split(/[/\\]/)
  return (
    <span className="md-file-path" title={path}>
      <FileCode size={14} className="md-file-path-icon" />
      <span className="md-file-path-text">
        {segments.map((seg, i) => (
          <span key={i}>
            {i > 0 && <span className="md-file-path-segment">/</span>}
            <span className="md-file-path-segment">{seg}</span>
          </span>
        ))}
      </span>
    </span>
  )
}

export const FileReplaceBlock = memo(function FileReplaceBlock({
  blockId,
  path,
  oldCode,
  newCode,
  isStreaming = false,
  initialApplied = false,
  verifyState,
  verifyMessage
}: {
  blockId?: number
  path: string
  oldCode: string
  newCode: string
  isStreaming?: boolean
  initialApplied?: boolean
  verifyState?: number
  verifyMessage?: string | null
}): React.JSX.Element {
  const { copied: copiedOld, copy: copyOld } = useCopyToClipboard()
  const { copied: copiedNew, copy: copyNew } = useCopyToClipboard()
  const { leftRef, rightRef, handleLeftScroll, handleRightScroll } = useScrollSync()
  const { workspaceId } = useWorkspace()
  const [applyState, setApplyState] = useState<'idle' | 'applied' | 'error'>(initialApplied ? 'applied' : 'idle')
  const { verifyState: effectiveVerifyState, verifyMessage: effectiveVerifyMessage } = useBlockVerifyState(blockId, verifyState, verifyMessage)

  const language = useMemo(() => getLanguageFromPath(path), [path])

  const { oldHighlights, newHighlights } = useMemo(
    () => computeLineDiff(oldCode, newCode),
    [oldCode, newCode]
  )

  const handleCopyOld = useCallback(async (): Promise<void> => {
    await copyOld(oldCode)
  }, [copyOld, oldCode])

  const handleCopyNew = useCallback(async (): Promise<void> => {
    await copyNew(newCode)
  }, [copyNew, newCode])

  const isVerifyInvalid = effectiveVerifyState === 2

  const handleApply = useCallback(async (): Promise<void> => {
    if (!workspaceId || blockId == null || isVerifyInvalid) return
    try {
      const result = await apiPost<{ success: boolean }>('/block/apply', { BlockId: blockId, WorkspaceId: workspaceId })
      if (result.success) {
        invalidateFileContentCache(workspaceId, path)
        setApplyState('applied')
      } else {
        setApplyState('error')
        throw new Error('Apply failed')
      }
    } catch (e) {
      setApplyState('error')
      throw e
    }
  }, [workspaceId, blockId, path, isVerifyInvalid])

  const handleUnapply = useCallback(async (): Promise<void> => {
    if (!workspaceId || blockId == null) return
    try {
      const result = await apiPost<{ success: boolean }>('/block/unapply', { BlockId: blockId, WorkspaceId: workspaceId })
      if (result.success) {
        invalidateFileContentCache(workspaceId, path)
        setApplyState('idle')
      } else {
        setApplyState('error')
        throw new Error('Unapply failed')
      }
    } catch (e) {
      setApplyState('error')
      throw e
    }
  }, [workspaceId, blockId, path])

  const handleClear = useCallback(async (): Promise<void> => {
    if (blockId == null) return
    try {
      await apiPost<{ success: boolean }>('/block/clear', { BlockId: blockId, WorkspaceId: workspaceId })
      setApplyState('idle')
    } catch (e) {
      console.error('Failed to clear block:', e)
    }
  }, [workspaceId, blockId])

  const handleMarkApplied = useCallback(async (): Promise<void> => {
    if (blockId == null) return
    try {
      await apiPost<{ success: boolean }>('/block/mark-applied', { BlockId: blockId, WorkspaceId: workspaceId })
      setApplyState('applied')
    } catch (e) {
      console.error('Failed to mark block applied:', e)
    }
  }, [workspaceId, blockId])

    const applyStatus: ApplyBlockStatus = applyState
    const stableKey = blockId != null ? `block:${blockId}` : `file-replace:${path}`
    const effectiveStatus = useApplyRegistration(handleApply, applyStatus, handleUnapply, stableKey, handleClear, handleMarkApplied)

  return (
    <div className="md-file-block md-file-replace-block">
      <div className="md-file-header">
        <div className="md-file-header-left">
          <span className="md-file-status-label edit">
            <Replace size={12} />
            EDIT
          </span>
          <FilePathDisplay path={path} />
          <VerifyBadge verifyState={effectiveVerifyState} verifyMessage={effectiveVerifyMessage} />
        </div>
        <div className="md-file-header-actions">
          {effectiveStatus === 'applied' ? (
            <button
              type="button"
              className="md-file-clear"
              onClick={handleClear}
              title="Clear applied state"
            >
              <X size={12} />
            </button>
          ) : (
            <button
              type="button"
              className="md-file-clear mark-applied"
              onClick={handleMarkApplied}
              title="Mark as applied"
            >
              <Check size={12} />
            </button>
          )}
          <button
            type="button"
            className={`md-file-apply unapply${effectiveStatus === 'applied' ? '' : ' disabled'}`}
            onClick={handleUnapply}
            disabled={effectiveStatus !== 'applied'}
            title={effectiveStatus === 'applied' ? 'Revert applied changes' : 'Apply changes first'}
          >
            <Undo2 size={12} />
          </button>
          <button
            type="button"
            className={`md-file-apply${effectiveStatus === 'applied' ? ' applied' : ''}${effectiveStatus === 'error' ? ' error' : ''}`}
            onClick={handleApply}
            disabled={effectiveStatus === 'applied' || isVerifyInvalid}
            title={
              isVerifyInvalid
                ? effectiveVerifyMessage || 'Verification failed'
                : effectiveStatus === 'applied'
                  ? 'Already applied'
                  : effectiveStatus === 'error'
                    ? 'Failed to apply'
                    : 'Apply changes'
            }
          >
            {effectiveStatus === 'applied' ? (
              <>
                <Check size={12} />
                <span>Applied</span>
              </>
            ) : effectiveStatus === 'error' ? (
              <>
                <X size={12} />
                <span>Error</span>
              </>
            ) : (
              <>
                <Check size={12} />
                <span>Apply</span>
              </>
            )}
          </button>
        </div>
      </div>
      <div className="md-file-diff">
        <div className="md-file-diff-side old">
          <div className="md-file-diff-header">
            <span className="md-file-replace-label old">
              <Search size={12} />
              SEARCH
            </span>
            <button
              type="button"
              className={`md-file-copy${copiedOld ? ' copied' : ''}`}
              onClick={handleCopyOld}
              title={copiedOld ? 'Copied' : 'Copy search code'}
              aria-label={copiedOld ? 'Copied' : 'Copy search code'}
            >
              {copiedOld ? <Check size={12} /> : <Copy size={12} />}
            </button>
          </div>
          <div ref={leftRef} className="md-file-code md-file-diff-code">
            <LinesDisplay
              code={oldCode}
              language={language}
              onScroll={handleLeftScroll}
              isStreaming={isStreaming}
              lineHighlights={oldHighlights}
            />
          </div>
        </div>
        <div className="md-file-diff-divider" />
        <div className="md-file-diff-side new">
          <div className="md-file-diff-header">
            <span className="md-file-replace-label new">
              <Replace size={12} />
              REPLACE
            </span>
            <button
              type="button"
              className={`md-file-copy${copiedNew ? ' copied' : ''}`}
              onClick={handleCopyNew}
              title={copiedNew ? 'Copied' : 'Copy replace code'}
              aria-label={copiedNew ? 'Copied' : 'Copy replace code'}
            >
              {copiedNew ? <Check size={12} /> : <Copy size={12} />}
            </button>
          </div>
          <div ref={rightRef} className="md-file-code md-file-diff-code">
            <LinesDisplay
              code={newCode}
              language={language}
              onScroll={handleRightScroll}
              isStreaming={isStreaming}
              lineHighlights={newHighlights}
            />
          </div>
        </div>
      </div>
    </div>
  )
})

export const FileMoveBlock = memo(function FileMoveBlock({
  blockId,
  oldPath,
  newPath,
  initialApplied = false,
  verifyState,
  verifyMessage
}: {
  blockId?: number
  oldPath: string
  newPath: string
  initialApplied?: boolean
  verifyState?: number
  verifyMessage?: string | null
}): React.JSX.Element {
  const { workspaceId } = useWorkspace()
  const oldFileState = useFileContent(oldPath)
  const newFileState = useFileContent(newPath)
  const [applyState, setApplyState] = useState<'idle' | 'applied' | 'error'>(initialApplied ? 'applied' : 'idle')
  const { verifyState: effectiveVerifyState, verifyMessage: effectiveVerifyMessage } = useBlockVerifyState(blockId, verifyState, verifyMessage)

  const isMoveApplied = useMemo(
    () =>
      oldFileState !== null && newFileState !== null && !oldFileState.exists && newFileState.exists,
    [oldFileState, newFileState]
  )
  const [prevIsMoveApplied, setPrevIsMoveApplied] = useState(isMoveApplied)
  if (isMoveApplied !== prevIsMoveApplied) {
    setPrevIsMoveApplied(isMoveApplied)
    if (isMoveApplied && applyState === 'idle') {
      setApplyState('applied')
    }
  }

  const isVerifyInvalid = effectiveVerifyState === 2

  const handleApply = useCallback(async (): Promise<void> => {
    if (!workspaceId || blockId == null || isVerifyInvalid) return
    try {
      const result = await apiPost<{ success: boolean }>('/block/apply', { BlockId: blockId, WorkspaceId: workspaceId })
      if (result.success) {
        invalidateFileContentCache(workspaceId, oldPath)
        invalidateFileContentCache(workspaceId, newPath)
        setApplyState('applied')
      } else {
        setApplyState('error')
        throw new Error('Apply failed')
      }
    } catch (e) {
      setApplyState('error')
      throw e
    }
  }, [workspaceId, blockId, oldPath, newPath, isVerifyInvalid])

  const handleUnapply = useCallback(async (): Promise<void> => {
    if (!workspaceId || blockId == null) return
    try {
      const result = await apiPost<{ success: boolean }>('/block/unapply', { BlockId: blockId, WorkspaceId: workspaceId })
      if (result.success) {
        invalidateFileContentCache(workspaceId, oldPath)
        invalidateFileContentCache(workspaceId, newPath)
        setApplyState('idle')
      } else {
        setApplyState('error')
        throw new Error('Unapply failed')
      }
    } catch (e) {
      setApplyState('error')
      throw e
    }
  }, [workspaceId, blockId, oldPath, newPath])

  const handleClear = useCallback(async (): Promise<void> => {
    if (blockId == null) return
    try {
      await apiPost<{ success: boolean }>('/block/clear', { BlockId: blockId, WorkspaceId: workspaceId })
      setApplyState('idle')
    } catch (e) {
      console.error('Failed to clear block:', e)
    }
  }, [workspaceId, blockId])

  const handleMarkApplied = useCallback(async (): Promise<void> => {
    if (blockId == null) return
    try {
      await apiPost<{ success: boolean }>('/block/mark-applied', { BlockId: blockId, WorkspaceId: workspaceId })
      setApplyState('applied')
    } catch (e) {
      console.error('Failed to mark block applied:', e)
    }
  }, [workspaceId, blockId])

    const stableKey = blockId != null ? `block:${blockId}` : `file-move:${oldPath}->${newPath}`
    const effectiveStatus = useApplyRegistration(handleApply, applyState, handleUnapply, stableKey, handleClear, handleMarkApplied)

    return (
        <div className="md-file-block">
            <div className="md-file-header">
                <div className="md-file-header-left">
                    <span className="md-file-status-label moved">
                        <MoveRight size={12} />
                        MOVE
                    </span>
                    <FilePathDisplay path={oldPath} />
                    <ArrowRight size={16} className="md-file-move-arrow" />
                    <FilePathDisplay path={newPath} />
                    <VerifyBadge verifyState={effectiveVerifyState} verifyMessage={effectiveVerifyMessage} />
                </div>
                        <div className="md-file-header-actions">
          {effectiveStatus === 'applied' ? (
            <button
              type="button"
              className="md-file-clear"
              onClick={handleClear}
              title="Clear applied state"
            >
              <X size={12} />
            </button>
          ) : (
            <button
              type="button"
              className="md-file-clear mark-applied"
              onClick={handleMarkApplied}
              title="Mark as applied"
            >
              <Check size={12} />
            </button>
          )}
          <button
            type="button"
            className={`md-file-apply unapply${effectiveStatus === 'applied' ? '' : ' disabled'}`}
            onClick={handleUnapply}
            disabled={effectiveStatus !== 'applied'}
            title={effectiveStatus === 'applied' ? 'Revert move' : 'Apply move first'}
          >
            <Undo2 size={12} />
          </button>
          <button
            type="button"
            className={`md-file-apply${effectiveStatus === 'applied' ? ' applied' : ''}${effectiveStatus === 'error' ? ' error' : ''}`}
            onClick={handleApply}
            disabled={effectiveStatus === 'applied' || isVerifyInvalid}
            title={
              isVerifyInvalid
                ? effectiveVerifyMessage || 'Verification failed'
                : effectiveStatus === 'applied'
                  ? 'Applied'
                  : effectiveStatus === 'error'
                    ? 'Failed to apply'
                    : 'Apply move'
            }
          >
            {effectiveStatus === 'applied' ? (
              <>
                <Check size={12} />
                <span>Applied</span>
              </>
            ) : effectiveStatus === 'error' ? (
              <>
                <X size={12} />
                <span>Error</span>
              </>
            ) : (
              <>
                <Check size={12} />
                <span>Apply</span>
              </>
            )}
          </button>
        </div>
      </div>
    </div>
  )
})

export const FileCopyBlock = memo(function FileCopyBlock({
  blockId,
  sourcePath,
  destPath,
  initialApplied = false,
  verifyState,
  verifyMessage
}: {
  blockId?: number
  sourcePath: string
  destPath: string
  initialApplied?: boolean
  verifyState?: number
  verifyMessage?: string | null
}): React.JSX.Element {
  const { workspaceId } = useWorkspace()
  const [applyState, setApplyState] = useState<'idle' | 'applied' | 'error'>(initialApplied ? 'applied' : 'idle')
  const { verifyState: effectiveVerifyState, verifyMessage: effectiveVerifyMessage } = useBlockVerifyState(blockId, verifyState, verifyMessage)

  const isVerifyInvalid = effectiveVerifyState === 2

  const handleApply = useCallback(async (): Promise<void> => {
    if (!workspaceId || blockId == null || isVerifyInvalid) return
    try {
      const result = await apiPost<{ success: boolean }>('/block/apply', { BlockId: blockId, WorkspaceId: workspaceId })
      if (result.success) {
        invalidateFileContentCache(workspaceId, destPath)
        setApplyState('applied')
      } else {
        setApplyState('error')
        throw new Error('Apply failed')
      }
    } catch (e) {
      setApplyState('error')
      throw e
    }
  }, [workspaceId, blockId, destPath, isVerifyInvalid])

  const handleUnapply = useCallback(async (): Promise<void> => {
    if (!workspaceId || blockId == null) return
    try {
      const result = await apiPost<{ success: boolean }>('/block/unapply', { BlockId: blockId, WorkspaceId: workspaceId })
      if (result.success) {
        invalidateFileContentCache(workspaceId, destPath)
        setApplyState('idle')
      } else {
        setApplyState('error')
        throw new Error('Unapply failed')
      }
    } catch (e) {
      setApplyState('error')
      throw e
    }
  }, [workspaceId, blockId, destPath])

  const handleClear = useCallback(async (): Promise<void> => {
    if (blockId == null) return
    try {
      await apiPost<{ success: boolean }>('/block/clear', { BlockId: blockId, WorkspaceId: workspaceId })
      setApplyState('idle')
    } catch (e) {
      console.error('Failed to clear block:', e)
    }
  }, [workspaceId, blockId])

  const handleMarkApplied = useCallback(async (): Promise<void> => {
    if (blockId == null) return
    try {
      await apiPost<{ success: boolean }>('/block/mark-applied', { BlockId: blockId, WorkspaceId: workspaceId })
      setApplyState('applied')
    } catch (e) {
      console.error('Failed to mark block applied:', e)
    }
  }, [workspaceId, blockId])

  const stableKey = blockId != null ? `block:${blockId}` : `file-copy:${sourcePath}->${destPath}`
  const effectiveStatus = useApplyRegistration(handleApply, applyState, handleUnapply, stableKey, handleClear, handleMarkApplied)

  return (
    <div className="md-file-block">
      <div className="md-file-header">
        <div className="md-file-header-left">
          <span className="md-file-status-label copy">
            <Copy size={12} />
            COPY
          </span>
          <FilePathDisplay path={sourcePath} />
          <ArrowRight size={16} className="md-file-move-arrow" />
          <FilePathDisplay path={destPath} />
          <VerifyBadge verifyState={effectiveVerifyState} verifyMessage={effectiveVerifyMessage} />
        </div>
        <div className="md-file-header-actions">
          {effectiveStatus === 'applied' ? (
            <button
              type="button"
              className="md-file-clear"
              onClick={handleClear}
              title="Clear applied state"
            >
              <X size={12} />
            </button>
          ) : (
            <button
              type="button"
              className="md-file-clear mark-applied"
              onClick={handleMarkApplied}
              title="Mark as applied"
            >
              <Check size={12} />
            </button>
          )}
          <button
            type="button"
            className={`md-file-apply unapply${effectiveStatus === 'applied' ? '' : ' disabled'}`}
            onClick={handleUnapply}
            disabled={effectiveStatus !== 'applied'}
            title={effectiveStatus === 'applied' ? 'Remove copied file' : 'Apply copy first'}
          >
            <Undo2 size={12} />
          </button>
          <button
            type="button"
            className={`md-file-apply${effectiveStatus === 'applied' ? ' applied' : ''}${effectiveStatus === 'error' ? ' error' : ''}`}
            onClick={handleApply}
            disabled={effectiveStatus === 'applied' || isVerifyInvalid}
            title={
              isVerifyInvalid
                ? effectiveVerifyMessage || 'Verification failed'
                : effectiveStatus === 'applied'
                  ? 'Applied'
                  : effectiveStatus === 'error'
                    ? 'Failed to apply'
                    : 'Apply copy'
            }
          >
            {effectiveStatus === 'applied' ? (
              <>
                <Check size={12} />
                <span>Applied</span>
              </>
            ) : effectiveStatus === 'error' ? (
              <>
                <X size={12} />
                <span>Error</span>
              </>
            ) : (
              <>
                <Check size={12} />
                <span>Apply</span>
              </>
            )}
          </button>
        </div>
      </div>
    </div>
  )
})

export const FileDeleteBlock = memo(function FileDeleteBlock({
  blockId,
  path,
  isStreaming = false,
  initialApplied = false,
  isBinary = false,
  blockContent,
  verifyState,
  verifyMessage
}: {
  blockId?: number
  path: string
  isStreaming?: boolean
  initialApplied?: boolean
  isBinary?: boolean
  blockContent?: string
  verifyState?: number
  verifyMessage?: string | null
}): React.JSX.Element {
  const { copied, copy } = useCopyToClipboard()
  const { workspaceId } = useWorkspace()
  const [applyState, setApplyState] = useState<'idle' | 'applied' | 'error'>(initialApplied ? 'applied' : 'idle')
  const language = useMemo(() => getLanguageFromPath(path), [path])
  const { verifyState: effectiveVerifyState, verifyMessage: effectiveVerifyMessage } = useBlockVerifyState(blockId, verifyState, verifyMessage)

  const isVerifyInvalid = effectiveVerifyState === 2
  const hasBlockContent = blockContent != null && blockContent !== ''
  const displayContent = blockContent ?? ''

  const handleCopy = useCallback(async (): Promise<void> => {
    if (!displayContent || isBinary) return
    await copy(displayContent)
  }, [copy, displayContent, isBinary])

  const handleApply = useCallback(async (): Promise<void> => {
    if (!workspaceId || blockId == null || isVerifyInvalid) return
    try {
      const result = await apiPost<{ success: boolean }>('/block/apply', { BlockId: blockId, WorkspaceId: workspaceId })
      if (result.success) {
        invalidateFileContentCache(workspaceId, path)
        setApplyState('applied')
      } else {
        setApplyState('error')
        throw new Error('Apply failed')
      }
    } catch (e) {
      setApplyState('error')
      throw e
    }
  }, [workspaceId, blockId, path, isVerifyInvalid])

  const handleUnapply = useCallback(async (): Promise<void> => {
    if (!workspaceId || blockId == null || isBinary) return
    try {
      const result = await apiPost<{ success: boolean }>('/block/unapply', { BlockId: blockId, WorkspaceId: workspaceId })
      if (result.success) {
        invalidateFileContentCache(workspaceId, path)
        setApplyState('idle')
      } else {
        setApplyState('error')
        throw new Error('Unapply failed')
      }
    } catch (e) {
      setApplyState('error')
      throw e
    }
  }, [workspaceId, blockId, path, isBinary])

  const handleClear = useCallback(async (): Promise<void> => {
    if (blockId == null) return
    try {
      await apiPost<{ success: boolean }>('/block/clear', { BlockId: blockId, WorkspaceId: workspaceId })
      setApplyState('idle')
    } catch (e) {
      console.error('Failed to clear block:', e)
    }
  }, [workspaceId, blockId])

  const handleMarkApplied = useCallback(async (): Promise<void> => {
    if (blockId == null) return
    try {
      await apiPost<{ success: boolean }>('/block/mark-applied', { BlockId: blockId, WorkspaceId: workspaceId })
      setApplyState('applied')
    } catch (e) {
      console.error('Failed to mark block applied:', e)
    }
  }, [workspaceId, blockId])

    const deleteStatus: ApplyBlockStatus = applyState
    const stableKey = blockId != null ? `block:${blockId}` : `file-delete:${path}`
    const effectiveStatus = useApplyRegistration(handleApply, deleteStatus, isBinary ? undefined : handleUnapply, stableKey, handleClear, handleMarkApplied)

        if (isVerifyInvalid && !hasBlockContent) {
    const isMalformedPath = !path || !path.trim()
    if (isMalformedPath) {
      return (
        <div className="md-file-block">
          <div className="md-file-header">
            <div className="md-file-header-left">
              <span className="md-file-status-label error">
                <CircleAlert size={12} />
                NOT FOUND
              </span>
              <FilePathDisplay path={path} />
            </div>
          </div>
          <div className="md-file-error">File not found — the path is invalid</div>
        </div>
      )
    }

    return (
      <div className="md-file-block">
        <div className="md-file-header">
          <div className="md-file-header-left">
            <span className="md-file-status-label deleted">
              <Trash2 size={12} />
              DELETE
            </span>
            <FilePathDisplay path={path} />
            <VerifyBadge verifyState={effectiveVerifyState} verifyMessage={effectiveVerifyMessage} />
          </div>
          <div className="md-file-header-actions">
            <button
              type="button"
              className={`md-file-apply${effectiveStatus === 'error' ? ' error' : ''}`}
              onClick={handleApply}
              disabled={isVerifyInvalid}
              title={isVerifyInvalid ? (effectiveVerifyMessage || 'Verification failed') : 'File not found — nothing to delete'}
            >
              {effectiveStatus === 'error' ? (
                <>
                  <X size={12} />
                  <span>Error</span>
                </>
              ) : (
                <>
                  <Check size={12} />
                  <span>Apply</span>
                </>
              )}
            </button>
          </div>
        </div>
        <div className="md-file-error">File not found in workspace</div>
      </div>
    )
  }

  return (
    <div className="md-file-block">
              <div className="md-file-header">
        <div className="md-file-header-left">
          <span className="md-file-status-label deleted">
            <Trash2 size={12} />
            DELETE
          </span>
          <FilePathDisplay path={path} />
          <VerifyBadge verifyState={effectiveVerifyState} verifyMessage={effectiveVerifyMessage} />
        </div>
                                <div className="md-file-header-actions">
          {!isBinary && (
            <button
              type="button"
              className={`md-file-copy${copied ? ' copied' : ''}`}
              onClick={handleCopy}
              title={copied ? 'Copied' : 'Copy content'}
              aria-label={copied ? 'Copied' : 'Copy content'}
            >
              {copied ? <Check size={12} /> : <Copy size={12} />}
            </button>
          )}
          {effectiveStatus === 'applied' ? (
            <button
              type="button"
              className="md-file-clear"
              onClick={handleClear}
              title="Clear applied state"
            >
              <X size={12} />
            </button>
          ) : (
            <button
              type="button"
              className="md-file-clear mark-applied"
              onClick={handleMarkApplied}
              title="Mark as applied"
            >
              <Check size={12} />
            </button>
          )}
          {isBinary ? (
            <button
              type="button"
              className="md-file-apply unapply disabled"
              disabled
              title="Cannot restore binary files"
            >
              <Undo2 size={12} />
            </button>
          ) : (
            <button
              type="button"
              className={`md-file-apply unapply${effectiveStatus === 'applied' ? '' : ' disabled'}`}
              onClick={handleUnapply}
              disabled={effectiveStatus !== 'applied'}
              title={effectiveStatus === 'applied' ? 'Restore deleted file' : 'Apply deletion first'}
            >
              <Undo2 size={12} />
            </button>
          )}
          <button
            type="button"
            className={`md-file-apply${effectiveStatus === 'applied' ? ' applied' : ''}${effectiveStatus === 'error' ? ' error' : ''}`}
            onClick={handleApply}
            disabled={effectiveStatus === 'applied' || isVerifyInvalid}
            title={
              isVerifyInvalid
                ? effectiveVerifyMessage || 'Verification failed'
                : effectiveStatus === 'applied'
                  ? 'Applied'
                  : effectiveStatus === 'error'
                    ? 'Failed to apply'
                    : 'Apply deletion'
            }
          >
            {effectiveStatus === 'applied' ? (
              <>
                <Check size={12} />
                <span>Applied</span>
              </>
            ) : effectiveStatus === 'error' ? (
              <>
                <X size={12} />
                <span>Error</span>
              </>
            ) : (
              <>
                <Check size={12} />
                <span>Apply</span>
              </>
            )}
          </button>
        </div>
      </div>
      {isBinary ? (
        <div className="md-file-binary-notice">Binary file — content not displayed</div>
      ) : !hasBlockContent && (effectiveVerifyState === 0 || effectiveVerifyState === undefined) ? (
        <div className="md-file-verifying">Verifying…</div>
      ) : (
        <div className="md-file-code">
          <LinesDisplay
            code={displayContent}
            language={language}
            isStreaming={isStreaming}
          />
        </div>
      )}
    </div>
  )
})

export const FileBlock = memo(function FileBlock({
  blockId,
  path,
  code,
  isStreaming = false,
  initialApplied = false,
  verifyState,
  verifyMessage
}: {
  blockId?: number
  path: string
  code: string
  isStreaming?: boolean
  initialApplied?: boolean
  verifyState?: number
  verifyMessage?: string | null
}): React.JSX.Element {
  const { copied, copy } = useCopyToClipboard()
  const fileState = useFileContent(path)
  const { workspaceId } = useWorkspace()
  const [applyState, setApplyState] = useState<'idle' | 'applied' | 'error'>(initialApplied ? 'applied' : 'idle')
  const language = useMemo(() => getLanguageFromPath(path), [path])
  const { verifyState: effectiveVerifyState, verifyMessage: effectiveVerifyMessage } = useBlockVerifyState(blockId, verifyState, verifyMessage)

  const handleCopy = useCallback(async (): Promise<void> => {
    await copy(code)
  }, [copy, code])

  const isVerifyInvalid = effectiveVerifyState === 2
  const isVerifiedValid = effectiveVerifyState === 1

  const handleApply = useCallback(async (): Promise<void> => {
    if (!workspaceId || blockId == null || (!fileState && !isVerifiedValid) || isVerifyInvalid) return
    try {
      const result = await apiPost<{ success: boolean }>('/block/apply', { BlockId: blockId, WorkspaceId: workspaceId })
      if (result.success) {
        invalidateFileContentCache(workspaceId, path)
        setApplyState('applied')
      } else {
        setApplyState('error')
        throw new Error('Apply failed')
      }
    } catch (e) {
      setApplyState('error')
      throw e
    }
  }, [workspaceId, blockId, path, fileState, isVerifiedValid, isVerifyInvalid])

  const handleUnapply = useCallback(async (): Promise<void> => {
    if (!workspaceId || blockId == null) return
    try {
      const result = await apiPost<{ success: boolean }>('/block/unapply', { BlockId: blockId, WorkspaceId: workspaceId })
      if (result.success) {
        invalidateFileContentCache(workspaceId, path)
        setApplyState('idle')
      } else {
        setApplyState('error')
        throw new Error('Unapply failed')
      }
    } catch (e) {
      setApplyState('error')
      throw e
    }
  }, [workspaceId, blockId, path])

  const handleClear = useCallback(async (): Promise<void> => {
    if (blockId == null) return
    try {
      await apiPost<{ success: boolean }>('/block/clear', { BlockId: blockId, WorkspaceId: workspaceId })
      setApplyState('idle')
    } catch (e) {
      console.error('Failed to clear block:', e)
    }
  }, [workspaceId, blockId])

  const handleMarkApplied = useCallback(async (): Promise<void> => {
    if (blockId == null) return
    try {
      await apiPost<{ success: boolean }>('/block/mark-applied', { BlockId: blockId, WorkspaceId: workspaceId })
      setApplyState('applied')
    } catch (e) {
      console.error('Failed to mark block applied:', e)
    }
  }, [workspaceId, blockId])

    const isFileApplied = useMemo(
    () =>
      fileState !== null &&
      fileState.exists &&
      fileState.content !== null &&
      fileState.content === code,
    [fileState, code]
  )

  const [prevIsFileApplied, setPrevIsFileApplied] = useState(isFileApplied)

  if (isFileApplied !== prevIsFileApplied) {
    setPrevIsFileApplied(isFileApplied)
    if (isFileApplied && applyState === 'idle') {
      setApplyState('applied')
    }
  }

  const stableKey = blockId != null ? `block:${blockId}` : `file-create:${path}`
  const effectiveStatus = useApplyRegistration(handleApply, applyState, handleUnapply, stableKey, handleClear, handleMarkApplied)

  const isCreated = fileState !== null && !fileState.exists

  return (
    <div className="md-file-block">
      <div className="md-file-header">
        <div className="md-file-header-left">
          {isCreated && (
            <span className="md-file-status-label created">
              <FilePlus size={12} />
              CREATE
            </span>
          )}
          <FilePathDisplay path={path} />
          <VerifyBadge verifyState={effectiveVerifyState} verifyMessage={effectiveVerifyMessage} />
        </div>
                                <div className="md-file-header-actions">
          <button
            type="button"
            className={`md-file-copy${copied ? ' copied' : ''}`}
            onClick={handleCopy}
            title={copied ? 'Copied' : 'Copy code'}
            aria-label={copied ? 'Copied' : 'Copy code'}
          >
            {copied ? <Check size={12} /> : <Copy size={12} />}
          </button>
          {effectiveStatus === 'applied' ? (
            <button
              type="button"
              className="md-file-clear"
              onClick={handleClear}
              title="Clear applied state"
            >
              <X size={12} />
            </button>
          ) : (
            <button
              type="button"
              className="md-file-clear mark-applied"
              onClick={handleMarkApplied}
              title="Mark as applied"
            >
              <Check size={12} />
            </button>
          )}
          <button
            type="button"
            className={`md-file-apply unapply${effectiveStatus === 'applied' ? '' : ' disabled'}`}
            onClick={handleUnapply}
            disabled={effectiveStatus !== 'applied'}
            title={effectiveStatus === 'applied' ? 'Delete created file' : 'Apply first'}
          >
            <Undo2 size={12} />
          </button>
          <button
            type="button"
            className={`md-file-apply${effectiveStatus === 'applied' ? ' applied' : ''}${effectiveStatus === 'error' ? ' error' : ''}`}
            onClick={handleApply}
            disabled={effectiveStatus === 'applied' || isVerifyInvalid}
            title={
              isVerifyInvalid
                ? effectiveVerifyMessage || 'Verification failed'
                : effectiveStatus === 'applied'
                  ? 'Applied'
                  : effectiveStatus === 'error'
                    ? 'Failed to apply'
                    : 'Apply changes'
            }
          >
            {effectiveStatus === 'applied' ? (
              <>
                <Check size={12} />
                <span>Applied</span>
              </>
            ) : effectiveStatus === 'error' ? (
              <>
                <X size={12} />
                <span>Error</span>
              </>
            ) : (
              <>
                <Check size={12} />
                <span>Apply</span>
              </>
            )}
          </button>
        </div>
      </div>
      <div className="md-file-code">
        <LinesDisplay code={code} language={language} isStreaming={isStreaming} />
      </div>
    </div>
  )
})

export const FeatureRequestBlock = memo(function FeatureRequestBlock({
  blockId,
  feature,
  initialExecuted = false
}: {
  blockId?: number
  feature: string
  initialExecuted?: boolean
}): React.JSX.Element {
  const { workspaceId } = useWorkspace()
  const [executed, setExecuted] = useState(initialExecuted)
  const featureName = feature && feature.trim() ? feature.trim() : 'Unknown feature'

  const handleRun = useCallback(async (): Promise<void> => {
    if (!workspaceId || blockId == null) return
    try {
      const result = await apiPost<{ success: boolean }>('/block/run', { BlockId: blockId, WorkspaceId: workspaceId })
      if (result.success) {
        setExecuted(true)
      } else {
        console.error('Failed to run feature block')
      }
    } catch (e) {
      console.error('Failed to run feature block:', e)
    }
  }, [workspaceId, blockId])

  const run = useRunRegistration(handleRun, blockId != null ? `feature:${blockId}` : undefined, blockId != null)

  return (
    <div className="md-file-block md-feature-block">
      <div className="md-file-header">
        <div className="md-file-header-left">
          <span className="md-file-status-label feature">
            <ListChecks size={12} />
            FEATURE
          </span>
          <span className="md-feature-name" title={featureName}>
            {featureName}
          </span>
        </div>
        <div className="md-file-header-actions">
          <button
            type="button"
            className="md-file-apply feature"
            onClick={run}
            title={executed ? 'Feature enabled' : 'Enable feature'}
          >
            {executed ? (
              <>
                <Check size={12} />
                <span>Enabled</span>
              </>
            ) : (
              <>
                <Play size={12} />
                <span>Run</span>
              </>
            )}
          </button>
        </div>
      </div>
    </div>
  )
})

export const TaskBlock = memo(function TaskBlock({
  blockId,
  taskId,
  files,
  description
}: {
  blockId?: number
  taskId: string
  files: string[]
  description: string
}): React.JSX.Element {
  const { copied, copy } = useCopyToClipboard()
  const { workspaceId } = useWorkspace()

  const buildMessage = useCallback(async (): Promise<string> => {
    if (!workspaceId) return description

    const results = await Promise.all(
      files.map(async (file) => {
        try {
          const result = await apiPost<{ exists: boolean }>('/workspace/fs/file-exists', {
            WorkspaceId: workspaceId,
            RelativePath: file
          })
          return { file, exists: result.exists }
        } catch {
          return { file, exists: true }
        }
      })
    )

    const missing = results.filter((r) => !r.exists).map((r) => r.file)
    return missing.length === 0 ? description : `Files: ${missing.join(', ')}\n${description}`
  }, [workspaceId, files, description])

  const handleCopy = useCallback(async (): Promise<void> => {
    const message = await buildMessage()
    await copy(message)
  }, [copy, buildMessage])

  const handleRun = useCallback(async (): Promise<void> => {
    if (!workspaceId || blockId == null) return
    try {
      const message = await buildMessage()
      const result = await apiPost<{ success: boolean; subContextId?: number | null }>(
        '/block/run',
        { BlockId: blockId, WorkspaceId: workspaceId }
      )
      window.dispatchEvent(
        new CustomEvent('task-run', {
          detail: {
            files,
            description: message,
            taskId,
            subContextId: result.subContextId ?? null,
            mode: 'Coding'
          }
        })
      )
    } catch (e) {
      console.error('Failed to run task:', e)
    }
  }, [workspaceId, blockId, files, buildMessage, taskId])

  const run = useRunRegistration(handleRun, blockId != null ? `task:${blockId}` : undefined, blockId != null)

  return (
    <div className="md-file-block md-task-block">
      <div className="md-file-header">
        <div className="md-file-header-left">
          <span className="md-file-status-label task">
            <ListChecks size={12} />
            TASK {taskId}
          </span>
          <span className="md-task-file-count" title={files.join(', ')}>
            {files.length} file{files.length !== 1 ? 's' : ''}
          </span>
        </div>
        <div className="md-file-header-actions">
          <button
            type="button"
            className={`md-file-copy${copied ? ' copied' : ''}`}
            onClick={handleCopy}
            title={copied ? 'Copied' : 'Copy description'}
            aria-label={copied ? 'Copied' : 'Copy description'}
          >
            {copied ? <Check size={12} /> : <Copy size={12} />}
          </button>
          <button type="button" className="md-file-apply task" onClick={run} title="Run task">
            <Play size={12} />
            <span>Run</span>
          </button>
        </div>
      </div>
      <div className="md-task-files-list">
        {files.length > 0 ? (
          files.map((f, i) => (
            <span key={i} className="md-task-file-chip" title={f}>
              <FilePathDisplay path={f} />
            </span>
          ))
        ) : (
          <span className="md-task-no-files">No files</span>
        )}
      </div>
      <div className="md-task-description">
        {description.split('\n').map((line, i) => (
          <p key={i} className="md-task-paragraph">
            {line || '\u00A0'}
          </p>
        ))}
      </div>
    </div>
  )
})

export const ReviewBlock = memo(function ReviewBlock({
  blockId,
  reviewId,
  files,
  description
}: {
  blockId?: number
  reviewId: string
  files: string[]
  description: string
}): React.JSX.Element {
  const { copied, copy } = useCopyToClipboard()
  const { workspaceId } = useWorkspace()

  const buildMessage = useCallback(async (): Promise<string> => {
    if (!workspaceId) return description

    const results = await Promise.all(
      files.map(async (file) => {
        try {
          const result = await apiPost<{ exists: boolean }>('/workspace/fs/file-exists', {
            WorkspaceId: workspaceId,
            RelativePath: file
          })
          return { file, exists: result.exists }
        } catch {
          return { file, exists: true }
        }
      })
    )

    const missing = results.filter((r) => !r.exists).map((r) => r.file)
    return missing.length === 0 ? description : `Files: ${missing.join(', ')}\n${description}`
  }, [workspaceId, files, description])

  const handleCopy = useCallback(async (): Promise<void> => {
    const message = await buildMessage()
    await copy(message)
  }, [copy, buildMessage])

  const handleRun = useCallback(async (): Promise<void> => {
    if (!workspaceId || blockId == null) return
    try {
      const message = await buildMessage()
      const result = await apiPost<{ success: boolean; subContextId?: number | null }>(
        '/block/run',
        { BlockId: blockId, WorkspaceId: workspaceId }
      )
      window.dispatchEvent(
        new CustomEvent('review-run', {
          detail: {
            files,
            description: message,
            taskId: reviewId,
            subContextId: result.subContextId ?? null,
            mode: 'Review'
          }
        })
      )
    } catch (e) {
      console.error('Failed to run review:', e)
    }
  }, [workspaceId, blockId, files, buildMessage, reviewId])

  const run = useRunRegistration(handleRun, blockId != null ? `review:${blockId}` : undefined, blockId != null)

  return (
    <div className="md-file-block md-review-block">
      <div className="md-file-header">
        <div className="md-file-header-left">
          <span className="md-file-status-label review">
            <ListChecks size={12} />
            REVIEW {reviewId}
          </span>
          <span className="md-task-file-count" title={files.join(', ')}>
            {files.length} file{files.length !== 1 ? 's' : ''}
          </span>
        </div>
        <div className="md-file-header-actions">
          <button
            type="button"
            className={`md-file-copy${copied ? ' copied' : ''}`}
            onClick={handleCopy}
            title={copied ? 'Copied' : 'Copy criteria'}
            aria-label={copied ? 'Copied' : 'Copy criteria'}
          >
            {copied ? <Check size={12} /> : <Copy size={12} />}
          </button>
          <button type="button" className="md-file-apply review" onClick={run} title="Run review">
            <Play size={12} />
            <span>Run</span>
          </button>
        </div>
      </div>
      <div className="md-task-files-list">
        {files.length > 0 ? (
          files.map((f, i) => (
            <span key={i} className="md-task-file-chip" title={f}>
              <FilePathDisplay path={f} />
            </span>
          ))
        ) : (
          <span className="md-task-no-files">No files</span>
        )}
      </div>
      <div className="md-task-description">
        {description.split('\n').map((line, i) => (
          <p key={i} className="md-task-paragraph">
            {line || '\u00A0'}
          </p>
        ))}
      </div>
    </div>
  )
})
