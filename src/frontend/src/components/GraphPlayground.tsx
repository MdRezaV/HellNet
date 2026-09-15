import React, { memo, useCallback, useEffect, useState } from 'react'
import { useWorkspace } from '../WorkspaceContext'
import { apiGet, apiPost } from '../utils/apiClient'
import '../styles/Settings.css'

interface GraphTooling {
  binFound: boolean
  binPath: string
  modelReady: boolean
  modelPath: string
  embeddingDim: number | null
}

interface GraphQueryNode {
  id: string
  label: string
  kind: string | null
  sourceFile: string
  line: string | null
  why: string | null
}

interface GraphQueryEdge {
  from: string
  to: string
  relation: string
}

interface GraphQueryResult {
  queryVector: number[] | null
  modelUsed: boolean
  seeds: GraphQueryNode[]
  nodes: GraphQueryNode[]
  edges: GraphQueryEdge[]
  godNodeLabels: string[]
  keywords?: string[]
  rawText?: string | null
  files?: string[]
}

function StatusRow({ label, ok, detail }: { label: string; ok: boolean; detail: string }): React.JSX.Element {
  return (
    <div className="settings-toggle-row">
      <div className="settings-toggle-info">
        <label>{label}</label>
        <span className="settings-toggle-desc">{detail}</span>
      </div>
      <span className={`settings-status-pill ${ok ? 'ok' : 'missing'}`}>{ok ? 'Ready' : 'Missing'}</span>
    </div>
  )
}

interface GraphStatus {
  exists: boolean
  status: string
}

function GraphPlayground(): React.JSX.Element {
  const { workspaceId } = useWorkspace()
  const [tooling, setTooling] = useState<GraphTooling | null>(null)
  const [toolingError, setToolingError] = useState(false)
  const [graphExists, setGraphExists] = useState<boolean | null>(null)
  const [text, setText] = useState('')
  const [running, setRunning] = useState(false)
  const [rebuilding, setRebuilding] = useState(false)
  const [rebuildMsg, setRebuildMsg] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [result, setResult] = useState<GraphQueryResult | null>(null)

  useEffect(() => {
    let cancelled = false
    apiGet<GraphTooling>('/graph/tooling')
      .then((t) => {
        if (!cancelled) setTooling(t)
      })
      .catch(() => {
        if (!cancelled) setToolingError(true)
      })
    return () => {
      cancelled = true
    }
  }, [])

  const refreshGraphExists = useCallback(async (): Promise<void> => {
    if (!workspaceId) {
      setGraphExists(null)
      return
    }
    try {
      const res = await apiGet<GraphStatus>(`/graph/status/${workspaceId}`)
      setGraphExists(res.exists)
    } catch {
      setGraphExists(null)
    }
  }, [workspaceId])

  useEffect(() => {
    refreshGraphExists().catch(() => {})
  }, [refreshGraphExists])

  const handleRun = useCallback(async (): Promise<void> => {
    if (!workspaceId || !text.trim() || running) return
    setRunning(true)
    setError(null)
    setResult(null)
    try {
      const res = await apiPost<GraphQueryResult>('/graph/query', {
        WorkspaceId: workspaceId,
        Text: text.trim()
      })
      setResult(res)
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Query failed')
    } finally {
      setRunning(false)
    }
  }, [workspaceId, text, running])

  const handleBuildOrRebuild = useCallback(async (): Promise<void> => {
    if (!workspaceId || rebuilding) return
    const isRebuild = graphExists === true
    if (isRebuild && !window.confirm('Delete graphify-out and rebuild the graph from scratch? This can take a while.')) return
    setRebuilding(true)
    setRebuildMsg(null)
    try {
      const res = await apiPost<{ ok: boolean }>(isRebuild ? '/graph/rebuild' : '/graph/build', { WorkspaceId: workspaceId })
      setRebuildMsg(res.ok ? (isRebuild ? 'Rebuild succeeded.' : 'Build succeeded.') : (isRebuild ? 'Rebuild failed — see backend log.' : 'Build failed — see backend log.'))
      await refreshGraphExists()
    } catch (e) {
      setRebuildMsg(e instanceof Error ? e.message : (isRebuild ? 'Rebuild failed' : 'Build failed'))
    } finally {
      setRebuilding(false)
    }
  }, [workspaceId, rebuilding, graphExists, refreshGraphExists])

  return (
    <>
      <section className="settings-section">
        <h3>Status</h3>
        {toolingError && <p className="settings-playground-error">Could not load tooling status.</p>}
        {tooling && (
          <>
            <StatusRow
              label="graphify binary"
              ok={tooling.binFound}
              detail={tooling.binFound ? tooling.binPath : `Not found (${tooling.binPath})`}
            />
            <StatusRow
              label="ONNX embedding model"
              ok={tooling.modelReady}
              detail={
                tooling.modelReady && tooling.embeddingDim != null
                  ? `${tooling.modelPath} (${tooling.embeddingDim}d)`
                  : tooling.modelPath
              }
            />
          </>
        )}
        {graphExists === false && (
          <p className="settings-toggle-desc">No graph for this workspace — building one creates graphify-out/.</p>
        )}
        <button
          type="button"
          className="settings-ok-btn"
          onClick={handleBuildOrRebuild}
          disabled={!workspaceId || rebuilding}
        >
          {rebuilding ? (graphExists === true ? 'Rebuilding…' : 'Building…') : (graphExists === true ? 'Rebuild Graph' : 'Build Graph')}
        </button>
        {rebuildMsg && <p className="settings-toggle-desc">{rebuildMsg}</p>}
      </section>
      <section className="settings-section">
        <h3>Query</h3>
        <textarea
          className="settings-playground-input"
          value={text}
          onChange={(e) => setText(e.target.value)}
          placeholder="Enter text to embed and retrieve against the workspace graph…"
          rows={3}
        />
        <button
          type="button"
          className="settings-ok-btn"
          onClick={handleRun}
          disabled={!workspaceId || !text.trim() || running}
        >
          {running ? 'Running…' : 'Run Query'}
        </button>
        {!workspaceId && <p className="settings-playground-error">Open a workspace to query its graph.</p>}
        {error && <p className="settings-playground-error">{error}</p>}
      </section>
      {result && (
        <section className="settings-section">
          <h3>ONNX output</h3>
          {!result.modelUsed || !result.queryVector ? (
            <p className="settings-toggle-desc">Model unavailable — ranking used keywords only.</p>
          ) : (
            <>
              <p className="settings-toggle-desc">
                {result.queryVector.length}d vector · norm{' '}
                {Math.sqrt(result.queryVector.reduce((s, v) => s + v * v, 0)).toFixed(4)}
              </p>
              <p className="settings-playground-vector">
                [{result.queryVector.slice(0, 12).map((v) => v.toFixed(4)).join(', ')}
                {result.queryVector.length > 12 ? ', …' : ''}]
              </p>
            </>
          )}
        </section>
      )}
      {result && result.keywords && result.keywords.length > 0 && (
        <section className="settings-section">
          <h3>Keywords ({result.keywords.length})</h3>
          <p className="settings-toggle-desc">{result.keywords.join(', ')}</p>
        </section>
      )}
      {result && (
        <section className="settings-section">
          <h3>Seeds ({result.seeds.length})</h3>
          {result.seeds.length === 0 && <p className="settings-toggle-desc">No matches.</p>}
          {result.seeds.map((s) => (
            <div key={s.id} className="settings-playground-node">
              <span className="settings-playground-label">{s.label}</span>
              <span className="settings-toggle-desc">
                {s.kind ?? ''} · {s.sourceFile}
                {s.line ? `:${s.line}` : ''} · {s.why ?? ''}
              </span>
            </div>
          ))}
        </section>
      )}
      {result && result.nodes.length > 0 && (
        <section className="settings-section">
          <h3>Nodes ({result.nodes.length})</h3>
          {result.nodes.map((n) => (
            <div key={n.id} className="settings-playground-node">
              <span className="settings-playground-label">{n.label}</span>
              <span className="settings-toggle-desc">
                {n.sourceFile}
                {n.line ? `:${n.line}` : ''}
              </span>
            </div>
          ))}
        </section>
      )}
      {result && result.edges.length > 0 && (
        <section className="settings-section">
          <h3>Edges ({result.edges.length})</h3>
          {result.edges.map((e, i) => (
            <div key={`${e.from}|${e.to}|${e.relation}|${i}`} className="settings-playground-node">
              <span className="settings-toggle-desc">
                {e.from} → {e.to} ({e.relation})
              </span>
            </div>
          ))}
        </section>
      )}
      {result && result.godNodeLabels.length > 0 && (
        <section className="settings-section">
          <h3>God nodes</h3>
          <p className="settings-toggle-desc">{result.godNodeLabels.join(', ')}</p>
        </section>
      )}
    </>
  )
}

export default memo(GraphPlayground)
