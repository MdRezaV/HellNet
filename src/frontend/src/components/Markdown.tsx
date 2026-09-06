import React, { Children, isValidElement, memo, useCallback, useEffect, useState, type ReactNode } from 'react'
import { FilePlus } from 'lucide-react'
import type { Components } from 'react-markdown'
import ReactMarkdown from 'react-markdown'
import remarkGfm from 'remark-gfm'
import remarkBreaks from 'remark-breaks'
import '../styles/Markdown.css'
import { detectLanguage } from '../utils/markdownLanguages'
import {
  FeatureRequestBlock,
  FileBlock,
  FileCopyBlock,
  FileDeleteBlock,
  FileIncludeAddButton,
  FileMoveBlock,
  FilePathDisplay,
  FileReplaceBlock,
  ReviewBlock,
  TaskBlock
} from './markdown/FileBlocks'

import { CommandBlock, CommitBlock, GenericCodeBlock } from './markdown/CodeBlocks'
import { DeferredHighlightingContext } from './markdown/DeferredHighlighting'
import { ApplyAllBar, ApplyAllProvider, FileIncludeProvider, RunnableProvider } from './markdown/ApplyAll'
import { useWorkspace } from '@renderer/WorkspaceContext'

import { StreamingContext, useIsStreaming } from './markdown/StreamingContext'

export interface ContentBlock {
  id: number
  blockType: number
  orderIndex: number
  data: string
  searchText: string
  isApplied: boolean
  isExecuted: boolean
  verifyState: number
  verifyMessage: string | null
}

interface MarkdownProps {
  content: string
  blocks?: ContentBlock[]
  isStreaming?: boolean
  deferHeavyRendering?: boolean
}

function extractText(node: ReactNode): string {
  if (typeof node === 'string') return node
  if (typeof node === 'number') return String(node)
  if (!node || typeof node !== 'object') return ''

  const stack: ReactNode[] = [node]
  const parts: string[] = []

  while (stack.length > 0) {
    const current = stack.pop()
    if (current == null) continue
    if (typeof current === 'string') {
      parts.push(current)
    } else if (typeof current === 'number') {
      parts.push(String(current))
    } else if (Array.isArray(current)) {
      for (let i = current.length - 1; i >= 0; i--) {
        stack.push(current[i])
      }
    } else if (typeof current === 'object' && 'props' in current) {
      const el = current as { type?: unknown; props?: { children?: ReactNode } }
      if (el.props?.children != null) {
        stack.push(el.props.children)
      } else if (el.type === 'br') {
        parts.push('\n')
      }
    }
  }

  return parts.join('')
}

// Defined at module scope so React does not unmount/remount code blocks on every
// render of <Markdown>. This was the primary source of lag during streaming.
const markdownRemarkPlugins = [remarkGfm, remarkBreaks]

function Pre({
  children,
  node: _node
}: React.ComponentPropsWithoutRef<'pre'> & { node?: unknown }): React.JSX.Element {
  void _node
  const isStreaming = useIsStreaming()
  let language = ''
  let codeText = ''

  Children.forEach(children, (child) => {
    if (isValidElement(child)) {
      const childProps = child.props as {
        className?: string
        children?: ReactNode
      }
      if (childProps.className) {
        const match = /language-(\w+)/.exec(childProps.className)
        if (match) language = match[1]
      }
      codeText = extractText(childProps.children).replace(/\n$/, '')
    }
  })

  if (language === 'command') {
    return <CommandBlock code={codeText} />
  }
  if (language === 'commit') {
    return <CommitBlock code={codeText} />
  }

  const resolvedLanguage = language || detectLanguage(codeText)

  // Only show label for explicitly-specified or auto-detected (non-text) languages
  const showLangLabel = !language && resolvedLanguage !== 'text'

  return (
    <GenericCodeBlock
      language={resolvedLanguage}
      code={codeText}
      showLangLabel={showLangLabel || !!language}
      isStreaming={isStreaming}
    />
  )
}

const markdownComponents: Components = {
  pre: Pre,
}

// Each segment is an independent, memoized ReactMarkdown instance.
// During streaming only the last segment's content changes, so all
// previous segments are skipped by React.memo — no re-parsing, no
// re-highlighting.
const MarkdownSegment = memo(function MarkdownSegment({
  content,
  isStreaming = false
}: {
  content: string
  isStreaming?: boolean
}): React.JSX.Element {
  return (
    <StreamingContext.Provider value={isStreaming}>
      <ReactMarkdown remarkPlugins={markdownRemarkPlugins} components={markdownComponents}>
        {content}
      </ReactMarkdown>
    </StreamingContext.Provider>
  )
})

function BlockRenderer({ block, isStreaming, verifyOverride, dataOverride }: {
  block: ContentBlock
  isStreaming: boolean
  verifyOverride?: { verifyState: number; verifyMessage: string | null }
  dataOverride?: string
}): React.JSX.Element | null {
  let data: any = {}
  try {
    data = JSON.parse(dataOverride ?? (block.data || '{}'))
  } catch (e) {
    // ignore
  }

  const verifyState = verifyOverride?.verifyState ?? block.verifyState ?? 0
  const verifyMessage = verifyOverride?.verifyMessage ?? block.verifyMessage ?? null

  switch (block.blockType) {
    case 0: // Text
      return <MarkdownSegment content={data.text || ''} isStreaming={isStreaming} />
    case 1: // FileDelete
      return (
        <FileDeleteBlock
          blockId={block.id}
          path={data.path}
          isStreaming={isStreaming}
          initialApplied={block.isApplied}
          isBinary={!!data.isBinary}
          blockContent={typeof data.content === 'string' ? data.content : undefined}
          verifyState={verifyState}
          verifyMessage={verifyMessage}
        />
      )
    case 2: // FileReplace
      return (
        <FileReplaceBlock
          blockId={block.id}
          path={data.path}
          oldCode={data.search}
          newCode={data.replace}
          isStreaming={isStreaming}
          initialApplied={block.isApplied}
          verifyState={verifyState}
          verifyMessage={verifyMessage}
        />
      )
    case 3: // FileCreate
      return (
        <FileBlock
          blockId={block.id}
          path={data.path}
          code={data.content}
          isStreaming={isStreaming}
          initialApplied={block.isApplied}
          verifyState={verifyState}
          verifyMessage={verifyMessage}
        />
      )
    case 4: // ShellCommand
      return (
        <CommandBlock
          blockId={block.id}
          code={data.command}
          initialExecuted={block.isExecuted}
          initialOutput={typeof data.output === 'string' ? data.output : ''}
        />
      )
    case 5: // Commit
      return <CommitBlock blockId={block.id} code={data.message} />
    case 6: // FileMove
      return (
        <FileMoveBlock
          blockId={block.id}
          oldPath={data.oldPath}
          newPath={data.newPath}
          initialApplied={block.isApplied}
          verifyState={verifyState}
          verifyMessage={verifyMessage}
        />
      )
    case 7: // FileCopy
      return (
        <FileCopyBlock
          blockId={block.id}
          sourcePath={data.sourcePath}
          destPath={data.destPath}
          initialApplied={block.isApplied}
          verifyState={verifyState}
          verifyMessage={verifyMessage}
        />
      )
    case 10: // Include
      return (
        <div className="md-file-block md-file-include-block">
          <div className="md-file-header">
            <div className="md-file-header-left">
              <span className="md-file-status-label include">
                <FilePlus size={12} />
                INCLUDE
              </span>
              <FilePathDisplay path={data.path} />
            </div>
            <div className="md-file-header-actions">
              <FileIncludeAddButton path={data.path} />
            </div>
          </div>
        </div>
      )
    case 11: // Task
      return <TaskBlock blockId={block.id} taskId={String(data.number)} files={data.files} description={data.description} />
    case 12: // FeatureRequest
      return <FeatureRequestBlock blockId={block.id} feature={data.feature} initialExecuted={block.isExecuted} />
    case 13: // Review
      return <ReviewBlock blockId={block.id} reviewId={String(data.number)} files={data.files ?? []} description={data.description ?? ''} />
    default:
      return null
  }
}

const Markdown = memo(function Markdown({
  content,
  blocks,
  isStreaming = false,
  deferHeavyRendering = false
}: MarkdownProps): React.JSX.Element {
  const { workspace } = useWorkspace()
  const [verifyOverrides, setVerifyOverrides] = useState<Map<number, { verifyState: number; verifyMessage: string | null }>>(new Map())
  const [dataOverrides, setDataOverrides] = useState<Map<number, string>>(new Map())

  const handleVerifyEvent = useCallback((e: Event) => {
    const detail = (e as CustomEvent).detail as { blockId?: number; verifyState?: number; verifyMessage?: string | null; data?: string } | undefined
    if (!detail || detail.blockId == null) return
    setVerifyOverrides((prev) => {
      const next = new Map(prev)
      next.set(detail.blockId!, { verifyState: detail.verifyState ?? 0, verifyMessage: detail.verifyMessage ?? null })
      return next
    })
    if (detail.data != null) {
      setDataOverrides((prev) => {
        const next = new Map(prev)
        next.set(detail.blockId!, detail.data!)
        return next
      })
    }
  }, [])

  useEffect(() => {
    window.addEventListener('block-verify-state-changed', handleVerifyEvent)
    return () => window.removeEventListener('block-verify-state-changed', handleVerifyEvent)
  }, [handleVerifyEvent])

  if (blocks && blocks.length > 0) {
    const lastIndex = blocks.length - 1
    return (
      <DeferredHighlightingContext.Provider value={deferHeavyRendering}>
        <ApplyAllProvider key={workspace ?? 'no-workspace'}>
          <FileIncludeProvider key={workspace ?? 'no-workspace'}>
            <RunnableProvider key={workspace ?? 'no-workspace'}>
              <div className="md-content">
                          {blocks.map((block, i) => (
              <BlockRenderer
                key={block.id}
                block={block}
                isStreaming={isStreaming && i === lastIndex}
                verifyOverride={verifyOverrides.get(block.id)}
                dataOverride={dataOverrides.get(block.id)}
              />
            ))}
                <ApplyAllBar />
              </div>
            </RunnableProvider>
          </FileIncludeProvider>
        </ApplyAllProvider>
      </DeferredHighlightingContext.Provider>
    )
  }

  return (
    <DeferredHighlightingContext.Provider value={deferHeavyRendering}>
      <ApplyAllProvider key={workspace ?? 'no-workspace'}>
        <FileIncludeProvider key={workspace ?? 'no-workspace'}>
          <RunnableProvider key={workspace ?? 'no-workspace'}>
            <div className="md-content">
              <MarkdownSegment content={content} isStreaming={isStreaming} />
              <ApplyAllBar />
            </div>
          </RunnableProvider>
        </FileIncludeProvider>
      </ApplyAllProvider>
    </DeferredHighlightingContext.Provider>
  )
})

export default Markdown
