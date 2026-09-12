import React, { memo } from 'react'
import { Settings } from 'lucide-react'
import type { GraphState } from '../hooks/useGraphStatus'
import '../styles/StatusBar.css'

interface StatusBarProps {
  lineCount: number | null
  tokenCount: number | null
  graphState?: GraphState | null
  onCopy: () => void
  onPaste: () => void
  onSettings: () => void
}

function formatLineCount(n: number | null): string {
  if (n === null) return 'Ready'
  if (n === 0) return '0 lines'
  if (n >= 1000) return (n / 1000).toFixed(2) + 'K lines'
  return n + ' lines'
}

function formatTokenCount(n: number | null): string {
  if (n === null) return ''
  if (n === 0) return '0 tokens'
  if (n >= 1000) return (n / 1000).toFixed(2) + 'K tokens'
  return n + ' tokens'
}

function formatStats(lineCount: number | null, tokenCount: number | null): string {
  if (lineCount === null || tokenCount === null) return 'Ready'
  return `${formatLineCount(lineCount)} - ${formatTokenCount(tokenCount)}`
}

function formatGraph(graphState: GraphState | null | undefined): string | null {
  if (!graphState || graphState === 'absent') return null
  if (graphState === 'building') return 'Code graph: building…'
  if (graphState === 'embedding') return 'Code graph: embedding…'
  if (graphState === 'error') return 'Code graph: error'
  return 'Code graph: ready'
}

const StatusBar = memo(function StatusBar({
  lineCount,
  tokenCount,
  graphState,
  onCopy,
  onPaste,
  onSettings
}: StatusBarProps): React.JSX.Element {
  const graphText = formatGraph(graphState)
  return (
    <div className="statusbar">
      <span className="statusbar-item">{formatStats(lineCount, tokenCount)}</span>
      {graphText && <span className="statusbar-item">{graphText}</span>}
      <span className="statusbar-spacer"></span>
      <div className="statusbar-btn-group">
        <button onClick={onPaste} className="statusbar-btn">
          PASTE
        </button>
        <button onClick={onCopy} className="statusbar-btn">
          COPY
        </button>
        <button onClick={onSettings} className="statusbar-btn" title="Settings">
          <Settings size={12} />
        </button>
      </div>
    </div>
  )
})

export default StatusBar
