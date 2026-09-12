import React, { memo, useCallback, useMemo, useRef, useState, type CSSProperties } from 'react'
import { PrismLight as SyntaxHighlighter } from 'react-syntax-highlighter'
import { Braces, Check, ChevronDown, Copy, GitCommit, Play, Terminal } from 'lucide-react'

const catppuccinPrism: Record<string, CSSProperties> = {
  'code[class*="language-"]': {
    color: 'var(--ctp-text)',
    background: 'none',
    whiteSpace: 'pre',
    wordSpacing: 'normal',
    wordBreak: 'normal',
    tabSize: 2,
    hyphens: 'none'
  },
  'pre[class*="language-"]': {
    color: 'var(--ctp-text)',
    background: 'transparent',
    whiteSpace: 'pre',
    wordSpacing: 'normal',
    wordBreak: 'normal',
    tabSize: 2,
    hyphens: 'none',
    overflow: 'auto'
  },
  comment: { color: 'var(--ctp-overlay0)', fontStyle: 'italic' },
  prolog: { color: 'var(--ctp-overlay0)' },
  doctype: { color: 'var(--ctp-overlay0)' },
  cdata: { color: 'var(--ctp-overlay0)' },
  punctuation: { color: 'var(--ctp-subtext0)' },
  namespace: { opacity: 0.7 },
  property: { color: 'var(--ctp-lavender)' },
  tag: { color: 'var(--ctp-mauve)' },
  boolean: { color: 'var(--ctp-peach)' },
  number: { color: 'var(--ctp-peach)' },
  constant: { color: 'var(--ctp-peach)' },
  symbol: { color: 'var(--ctp-peach)' },
  deleted: { color: 'var(--ctp-red)' },
  selector: { color: 'var(--ctp-green)' },
  'attr-name': { color: 'var(--ctp-peach)' },
  string: { color: 'var(--ctp-green)' },
  char: { color: 'var(--ctp-green)' },
  builtin: { color: 'var(--ctp-blue)' },
  inserted: { color: 'var(--ctp-green)' },
  operator: { color: 'var(--ctp-sky, var(--ctp-blue))' },
  entity: { color: 'var(--ctp-blue)', cursor: 'help' },
  url: { color: 'var(--ctp-blue)' },
  variable: { color: 'var(--ctp-text)' },
  atrule: { color: 'var(--ctp-mauve)' },
  'attr-value': { color: 'var(--ctp-green)' },
  function: { color: 'var(--ctp-blue)' },
  'function-variable': { color: 'var(--ctp-blue)' },
  'class-name': { color: 'var(--ctp-yellow, var(--ctp-peach))' },
  keyword: { color: 'var(--ctp-mauve)' },
  regex: { color: 'var(--ctp-pink, var(--ctp-red))' },
  important: { color: 'var(--ctp-red)', fontWeight: 'bold' },
  bold: { fontWeight: 'bold' },
  italic: { fontStyle: 'italic' }
}
import { useCopyToClipboard } from '@renderer/hooks/useCopyToClipboard.ts'
import { useLoading } from '../../LoadingContext'
import { useRunRegistration } from '@renderer/hooks/useApplyAll'
import { useDeferHeavyRendering, useDeferredHighlighting } from './DeferredHighlighting'
import { useWorkspace } from '../../WorkspaceContext'
import { apiPost } from '@/utils/apiClient'
import { summarizeCommand, trimDisplayEdges } from '@/utils/markdownLanguages.ts'
import { handleCollapsibleHeaderClick, useBlockCollapse } from './useBlockCollapse'

function dedentCode(code: string): string {
  const lines = code.split('\n')

  let minIndent = Infinity
  for (const line of lines) {
    if (line.trim() === '') continue
    const match = line.match(/^(\s*)/)
    const indent = match ? match[1].length : 0
    if (indent < minIndent) {
      minIndent = indent
    }
  }

  if (!isFinite(minIndent) || minIndent === 0) return code

  return lines
    .map((line) => {
      if (line.trim() === '') return line
      return line.slice(minIndent)
    })
    .join('\n')
}

export type LineHighlight = 'added' | 'removed' | 'unchanged'

export const LinesDisplay = memo(function LinesDisplay({
  code,
  language,
  onScroll,
  isStreaming = false,
  lineHighlights
}: {
  code: string
  language?: string
  onScroll?: () => void
  isStreaming?: boolean
  lineHighlights?: LineHighlight[]
}): React.JSX.Element {
  const dedentedCode = useMemo(() => trimDisplayEdges(dedentCode(code)), [code])
  const lines = useMemo(() => dedentedCode.split('\n'), [dedentedCode])
  const hasSyntax = useMemo(() => language && language !== 'text', [language])
  const gutterRef = useRef<HTMLDivElement>(null)
  const codeRef = useRef<HTMLDivElement>(null)
  const deferHeavy = useDeferHeavyRendering()
  const highlightReady = useDeferredHighlighting(deferHeavy, codeRef)
  const showPlain = isStreaming || (deferHeavy && !highlightReady)

  const handleCodeScroll = useCallback(() => {
    if (gutterRef.current && codeRef.current) {
      gutterRef.current.scrollTop = codeRef.current.scrollTop
    }
    onScroll?.()
  }, [onScroll])

  const handleGutterScroll = useCallback(() => {
    if (gutterRef.current && codeRef.current) {
      codeRef.current.scrollTop = gutterRef.current.scrollTop
    }
  }, [])

  const lineProps = useMemo(() => {
    if (!lineHighlights) return undefined
    return (lineNumber: number): Record<string, string> => {
      const status = lineHighlights[lineNumber - 1]
      if (!status || status === 'unchanged') return {}
      return { className: `md-file-line-${status}` }
    }
  }, [lineHighlights])

  return (
    <>
      <div className="md-file-gutter" ref={gutterRef} onScroll={handleGutterScroll}>
        {lines.map((_, i) => {
          const hl = lineHighlights?.[i]
          return (
            <div
              key={i}
              className={`md-file-line-number${hl && hl !== 'unchanged' ? ` ${hl}` : ''}`}
            >
              {i + 1}
            </div>
          )
        })}
      </div>
      <div className="md-file-code-scroll" onScroll={handleCodeScroll} ref={codeRef}>
        {hasSyntax && !showPlain ? (
          <SyntaxHighlighter
            language={language}
            style={catppuccinPrism}
            className="md-file-syntax"
            wrapLines={!!lineHighlights}
            lineProps={lineProps}
          >
            {dedentedCode}
          </SyntaxHighlighter>
        ) : (
          <div className="md-file-code-lines">
            {lines.map((line, i) => {
              const hl = lineHighlights?.[i]
              return (
                <div
                  key={i}
                  className={`md-file-line-content${hl && hl !== 'unchanged' ? ` md-file-line-${hl}` : ''}`}
                >
                  <code>{line || '\u200B'}</code>
                </div>
              )
            })}
          </div>
        )}
      </div>
    </>
  )
})

export const CommandBlock = memo(function CommandBlock({
  blockId,
  code,
  initialExecuted = false,
  initialOutput = '',
  isStreaming = false
}: {
  blockId?: number
  code: string
  initialExecuted?: boolean
  initialOutput?: string
  isStreaming?: boolean
}): React.JSX.Element {
  const { workspaceId } = useWorkspace()
  const { beginTask, endTask } = useLoading()
  const memoizedCode = useMemo(() => trimDisplayEdges(dedentCode(code)), [code])
  const commandTitle = useMemo(() => summarizeCommand(memoizedCode), [memoizedCode])
  const [executed, setExecuted] = useState(initialExecuted)
  const [output, setOutput] = useState(() => trimDisplayEdges(initialOutput))
  const [running, setRunning] = useState(false)
  const { collapsed, toggleCollapsed, expand } = useBlockCollapse(isStreaming)

  const handleRun = useCallback(async (): Promise<void> => {
    if (!workspaceId || blockId == null || running) return
    setRunning(true)
    expand()
    beginTask()
    try {
      const result = await apiPost<{ success: boolean; block?: { data?: string; isExecuted?: boolean } }>(
        '/block/run',
        { BlockId: blockId, WorkspaceId: workspaceId }
      )
      if (!result.success) throw new Error('Run failed')
      const data = result.block?.data
      if (data) {
        try {
          const parsed = JSON.parse(data) as { output?: unknown }
          if (typeof parsed.output === 'string') setOutput(trimDisplayEdges(parsed.output))
        } catch {
          // ignore malformed block data
        }
      }
      setExecuted(true)
    } catch (e) {
      console.error('Failed to run command:', e)
    } finally {
      setRunning(false)
      endTask()
    }
  }, [workspaceId, blockId, running, beginTask, endTask, expand])

  const run = useRunRegistration(handleRun, blockId != null ? `command:${blockId}` : undefined, blockId != null)

  return (
    <div className="md-file-block md-command-block">
      <div
        className={`md-file-header md-collapsible${collapsed ? ' collapsed' : ''}`}
        onClick={(e) => handleCollapsibleHeaderClick(e, toggleCollapsed)}
        title={collapsed ? 'Expand' : 'Collapse'}
      >
        <div className="md-file-header-left">
          <ChevronDown size={12} className={`md-collapse-chevron${collapsed ? ' collapsed' : ''}`} />
          <span className="md-file-status-label command">
            <Terminal size={12} />
            Command
          </span>
          {commandTitle !== '' && (
            <span className="md-command-title" title={memoizedCode}>
              {commandTitle}
            </span>
          )}
        </div>
        <div className="md-file-header-actions">
          <button
            type="button"
            className={`md-file-apply${executed ? ' applied' : ''}`}
            onClick={run}
            disabled={running || executed}
            title={running ? 'Command running…' : executed ? 'Command executed' : 'Run command'}
          >
            {running ? (
              <span>Running…</span>
            ) : executed ? (
              <>
                <Check size={12} />
                <span>Executed</span>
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
      {!collapsed && (
        <>
          <div className="md-file-code">
            <div className="md-file-code-scroll">
              <SyntaxHighlighter language="bash" style={catppuccinPrism} className="md-command-syntax">
                {memoizedCode}
              </SyntaxHighlighter>
            </div>
          </div>
          {output !== '' && (
            <pre className="md-command-output">
              <code>{output}</code>
            </pre>
          )}
        </>
      )}
    </div>
  )
})

export const CommitBlock = memo(function CommitBlock({
  blockId,
  code,
  initialExecuted = false
}: {
  blockId?: number
  code: string
  initialExecuted?: boolean
}): React.JSX.Element {
  const { copied, copy } = useCopyToClipboard()
  const { workspaceId } = useWorkspace()
  const { beginTask, endTask } = useLoading()
  const [executed, setExecuted] = useState(initialExecuted)
  const [running, setRunning] = useState(false)

  const handleCommit = useCallback(async (): Promise<void> => {
    if (!workspaceId || blockId == null || running) return
    setRunning(true)
    beginTask()
    try {
      const result = await apiPost<{ success: boolean }>('/block/run', { BlockId: blockId, WorkspaceId: workspaceId })
      if (!result.success) throw new Error('Commit failed')
      setExecuted(true)
    } catch (e) {
      console.error('Failed to run commit:', e)
      throw e
    } finally {
      setRunning(false)
      endTask()
    }
  }, [workspaceId, blockId, running, beginTask, endTask])

  const handleCopy = useCallback(async (): Promise<void> => {
    await copy(code)
  }, [copy, code])

  // Manual-only: never registered as runnable, so Run All / Continue skip it.
  const run = useCallback((): Promise<void> => handleCommit().catch(() => {}), [handleCommit])

  return (
    <div className="md-file-block md-commit-block">
      <div className="md-file-header">
        <div className="md-file-header-left">
          <span className="md-file-status-label commit">
            <GitCommit size={12} />
            Commit
          </span>
          <span className="md-commit-text" title={code}>
            {code}
          </span>
        </div>
        <div className="md-file-header-actions">
          <button
            type="button"
            className={`md-file-copy${copied ? ' copied' : ''}`}
            onClick={handleCopy}
            title={copied ? 'Copied' : 'Copy commit message'}
            aria-label={copied ? 'Copied' : 'Copy commit message'}
          >
            {copied ? <Check size={12} /> : <Copy size={12} />}
          </button>
          <button
            type="button"
            className={`md-file-apply${executed ? ' applied' : ''}`}
            onClick={run}
            disabled={running || executed}
            title={running ? 'Committing…' : executed ? 'Committed (docs/ excluded)' : 'Stage all except docs/ and commit'}
          >
            {running ? (
              <span>Committing…</span>
            ) : executed ? (
              <>
                <Check size={12} />
                <span>Committed</span>
              </>
            ) : (
              <>
                <GitCommit size={12} />
                <span>Commit</span>
              </>
            )}
          </button>
        </div>
      </div>
    </div>
  )
})

export const GenericCodeBlock = memo(function GenericCodeBlock({
  language,
  code,
  showLangLabel,
  isStreaming = false
}: {
  language: string
  code: string
  showLangLabel: boolean
  isStreaming?: boolean
}): React.JSX.Element {
  const { copied, copy } = useCopyToClipboard()
  const deferHeavy = useDeferHeavyRendering()
  const containerRef = useRef<HTMLDivElement>(null)
  const highlightReady = useDeferredHighlighting(deferHeavy, containerRef)
  const showPlain = isStreaming || (deferHeavy && !highlightReady)
  const memoizedCode = useMemo(() => trimDisplayEdges(dedentCode(code)), [code])
  const { collapsed, toggleCollapsed } = useBlockCollapse(isStreaming)

  const handleCopy = useCallback(async (): Promise<void> => {
    await copy(code)
  }, [copy, code])

  return (
    <div className="md-file-block md-code-block" ref={containerRef}>
      <div
        className={`md-file-header md-collapsible${collapsed ? ' collapsed' : ''}`}
        onClick={(e) => handleCollapsibleHeaderClick(e, toggleCollapsed)}
        title={collapsed ? 'Expand' : 'Collapse'}
      >
        <div className="md-file-header-left">
          <ChevronDown size={12} className={`md-collapse-chevron${collapsed ? ' collapsed' : ''}`} />
          <span className="md-file-status-label code">
            <Braces size={12} />
            {showLangLabel ? language : 'Code'}
          </span>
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
        </div>
      </div>
      {!collapsed && (
      <div className="md-file-code">
        <div className="md-file-code-scroll">
          {showPlain ? (
            <pre className="md-code-plain">
              <code>{memoizedCode}</code>
            </pre>
          ) : (
            <SyntaxHighlighter language={language} style={catppuccinPrism} className="md-code-syntax">
              {memoizedCode}
            </SyntaxHighlighter>
          )}
        </div>
      </div>
      )}
    </div>
  )
})
