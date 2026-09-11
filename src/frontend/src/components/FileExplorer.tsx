import {
  type ForwardedRef,
  forwardRef,
  memo,
  useCallback,
  useEffect,
  useImperativeHandle,
  useMemo,
  useRef,
  useState
} from 'react'
import {
  ChevronDown,
  ChevronRight,
  Eraser,
  Folder,
  Folder as FolderBig,
  FolderOpen,
  History,
  Loader2,
  Search,
  X
} from 'lucide-react'
import { useVirtualizer } from '@tanstack/react-virtual'
import FileIcon from './FileIcon'
import '../styles/FileExplorer.css'
import { apiPost, apiGet } from '../utils/apiClient'
import { useWorkspace } from '../WorkspaceContext'
import { useGraphStatus } from '../hooks/useGraphStatus'

function GraphStatusBadge({
  workspaceId,
  graphEventTick,
  graphBuilding
}: {
  workspaceId: number | null | undefined
  graphEventTick: number
  graphBuilding: boolean
}): React.JSX.Element {
  const status = useGraphStatus(workspaceId ?? null, graphEventTick)
  if (graphBuilding) {
    return <div className="explorer-footer-feature"><span>Code graph: building…</span></div>
  }
  if (status === 'absent') return <></>
  if (status === 'error') {
    return <div className="explorer-footer-feature"><span>Code graph: error</span></div>
  }
  return <div className="explorer-footer-feature"><span>Code graph: ready</span></div>
}

export type FileTag = 'PND' | 'INQ' | 'ADD'

interface FileNode {
  name: string
  path: string
  type: 'file' | 'directory'
  children?: FileNode[]
  isBinary?: boolean
  isHell?: boolean
  leafPaths: string[]
}

type CheckState = 'checked' | 'unchecked' | 'indeterminate'

function getCheckState(node: FileNode, fileStates: Map<string, FileTag>): CheckState {
  const selectablePaths = node.leafPaths
  if (selectablePaths.length === 0) return 'unchecked'
  let checkedCount = 0
  for (const p of selectablePaths) {
    if (fileStates.has(p)) checkedCount++
  }
  if (checkedCount === 0) return 'unchecked'
  if (checkedCount === selectablePaths.length) return 'checked'
  return 'indeterminate'
}

const TAG_CHARS: Record<FileTag, string> = {
  PND: 'P',
  INQ: 'I',
  ADD: 'A'
}

const TAG_ORDER: FileTag[] = ['PND', 'INQ', 'ADD']

function getNodeTags(node: FileNode, fileStates: Map<string, FileTag>): FileTag[] {
  if (node.type === 'file') {
    const tag = fileStates.get(node.path)
    return tag ? [tag] : []
  }
  const tagSet = new Set<FileTag>()
  for (const p of node.leafPaths) {
    const t = fileStates.get(p)
    if (t) tagSet.add(t)
  }
  return TAG_ORDER.filter((t) => tagSet.has(t))
}

interface StructureNode {
  node: FileNode
  level: number
  isOpen: boolean
  hasChildren: boolean
}

interface FlatNode extends StructureNode {
  checkState: CheckState
  tags: FileTag[]
}

function flattenStructure(
  nodes: FileNode[],
  expandedDirs: Set<string>,
  level: number = 0
): StructureNode[] {
  const result: StructureNode[] = []
  for (const node of nodes) {
    const isOpen = node.type === 'directory' && expandedDirs.has(node.path)
    const hasChildren = node.type === 'directory' && !!node.children && node.children.length > 0
    result.push({ node, level, isOpen, hasChildren })
    if (isOpen && node.children) {
      result.push(...flattenStructure(node.children, expandedDirs, level + 1))
    }
  }
  return result
}

function annotateStructure(
  structure: StructureNode[],
  fileStates: Map<string, FileTag>
): FlatNode[] {
  return structure.map((s) => ({
    ...s,
    checkState: getCheckState(s.node, fileStates),
    tags: getNodeTags(s.node, fileStates)
  }))
}

const VirtualTreeNode = memo(function VirtualTreeNode({
  node,
  level,
  isOpen,
  hasChildren,
  checkState,
  tags,
  isFocused,
  onToggle,
  onToggleExpand,
  onFocusNode
}: {
  node: FileNode
  level: number
  isOpen: boolean
  hasChildren: boolean
  checkState: CheckState
  tags: FileTag[]
  isFocused: boolean
  onToggle: (paths: string[], checked: boolean) => void
  onToggleExpand: (path: string, expanded: boolean) => void
  onFocusNode: (path: string) => void
}): React.JSX.Element {
  const isBinary = node.type === 'file' && !!node.isBinary
  const isHell = node.type === 'file' && !!node.isHell
  const selectablePaths = node.leafPaths
  const isDisabled = selectablePaths.length === 0
  const showCheckbox = !isBinary && !isHell

  const handleCheckboxChange = (e: React.ChangeEvent<HTMLInputElement>): void => {
    e.stopPropagation()
    const paths = node.leafPaths
    if (paths.length === 0) return
    onToggle(paths, e.target.checked)
  }

  const handleCheckboxClick = (e: React.MouseEvent): void => {
    e.stopPropagation()
  }

  const handleRowClick = (): void => {
    onFocusNode(node.path)
    if (hasChildren && node.type === 'directory') {
      onToggleExpand(node.path, !isOpen)
    } else if (node.type === 'file' && !isDisabled) {
      if (node.leafPaths.length > 0) {
        onToggle(node.leafPaths, checkState !== 'checked')
      }
    }
  }

  return (
    <div
      className={`tree-node${isFocused ? ' tree-node--focused' : ''}`}
      style={{ paddingLeft: `${level * 16}px` }}
      onClick={handleRowClick}
    >
      <span className="tree-chevron">
        {hasChildren ? isOpen ? <ChevronDown /> : <ChevronRight /> : null}
      </span>
      {showCheckbox && (
        <span className="tree-checkbox" onClick={handleCheckboxClick}>
          <input
            type="checkbox"
            checked={checkState === 'checked'}
            disabled={isDisabled}
            ref={(el) => {
              if (el) {
                el.indeterminate = checkState === 'indeterminate'
              }
            }}
            onChange={handleCheckboxChange}
          />
        </span>
      )}
      <span className={`tree-icon ${node.type === 'directory' ? 'folder' : 'file'}`}>
        {node.type === 'directory' ? <Folder size={15} /> : <FileIcon name={node.name} />}
      </span>
      <span className={`tree-label${isBinary ? ' tree-label--binary' : ''}`}>{node.name}</span>
      {isHell && <span className="tree-tag tree-tag--HELL">HELL</span>}
      {isBinary && !isHell && <span className="tree-tag tree-tag--BIN">BIN</span>}
      {tags.map((tag) => (
        <span key={tag} className={`tree-tag tree-tag--${tag}`}>
          {node.type === 'file' ? tag : TAG_CHARS[tag]}
        </span>
      ))}
    </div>
  )
})

function sortTree(nodes: FileNode[]): FileNode[] {
  const sorted = [...nodes]
    .sort((a, b) => {
      if (a.type !== b.type) {
        return a.type === 'directory' ? -1 : 1
      }
      return a.name.localeCompare(b.name)
    })
    .map((node) => {
      if (node.children) {
        return { ...node, children: sortTree(node.children) }
      }
      return node
    })
  return populateLeafPaths(sorted)
}

function populateLeafPaths(nodes: FileNode[]): FileNode[] {
  return nodes.map((node) => {
    if (node.type === 'file') {
      return { ...node, leafPaths: node.isBinary || node.isHell ? [] : [node.path] }
    }
    if (!node.children || node.children.length === 0) {
      return { ...node, leafPaths: [] }
    }
    const children = populateLeafPaths(node.children)
    const leafPaths = children.flatMap((c) => c.leafPaths)
    return { ...node, children, leafPaths }
  })
}

function collectAllPaths(nodes: FileNode[]): {
  filePaths: Set<string>
  dirPaths: Set<string>
  selectablePaths: Set<string>
} {
  const filePaths = new Set<string>()
  const dirPaths = new Set<string>()
  const selectablePaths = new Set<string>()
  const walk = (list: FileNode[]): void => {
    for (const n of list) {
      if (n.type === 'file') {
        filePaths.add(n.path)
        if (!n.isBinary && !n.isHell) selectablePaths.add(n.path)
      } else {
        dirPaths.add(n.path)
      }
      if (n.children) walk(n.children)
    }
  }
  walk(nodes)
  return { filePaths, dirPaths, selectablePaths }
}

function toRelative(absolutePath: string, workspaceRoot: string): string {
  let rel = absolutePath
  if (rel.startsWith(workspaceRoot)) {
    rel = rel.substring(workspaceRoot.length)
    if (rel.startsWith('/') || rel.startsWith('\\')) rel = rel.substring(1)
  }
  return rel.replace(/\\/g, '/')
}

function relativizeTree(nodes: FileNode[], workspaceRoot: string): FileNode[] {
  return nodes.map((node) => {
    const relPath = toRelative(node.path, workspaceRoot)
    const result: FileNode = { ...node, path: relPath }
    if (node.children) {
      result.children = relativizeTree(node.children, workspaceRoot)
    }
    return result
  })
}

function filterTree(nodes: FileNode[], q: string, contentMatches?: Set<string>): FileNode[] {
  if (!q) return nodes
  const result: FileNode[] = []
  for (const node of nodes) {
    const nameMatch = node.name.toLowerCase().includes(q)
    const contentMatch = contentMatches?.has(node.path) ?? false
    const match = nameMatch || contentMatch
    let filteredChildren: FileNode[] | undefined
    if (node.children) {
      filteredChildren = filterTree(node.children, q, contentMatches)
    }
    if (match || (filteredChildren && filteredChildren.length > 0)) {
      result.push({ ...node, children: filteredChildren ?? node.children })
    }
  }
  return result
}

const FEATURES: Array<{ bit: number; label: string }> = [
  { bit: 1, label: 'Dir Structure' },
  { bit: 2, label: 'Claude.md / Project.md' },
  { bit: 4, label: 'Code Graph' },
  { bit: 8, label: 'Commit History' },
  { bit: 16, label: 'Uncommitted Diff' },
  { bit: 32, label: 'Branch / Status' },
  { bit: 64, label: 'Symbol Outline' },
]

export interface FileExplorerHandle {
  focusSearch: () => void
}

interface FileExplorerProps {
  workspace: string | null
  onWorkspaceChange: (path: string | null) => void
  fileStates: Map<string, FileTag>
  expandedDirs: Set<string>
  onToggleFile: (paths: string[], checked: boolean) => void
  onToggleExpand: (path: string, expanded: boolean) => void
  onClearSelections: () => void
  onFilePathsChange: (paths: Set<string>) => void
  onDirPathsChange: (paths: Set<string>) => void
  featureTags: Map<number, FileTag>
  onFeatureToggle: (feature: number, checked: boolean) => void
  refreshTrigger: number
  graphEventTick?: number
  graphBuilding?: boolean
  workspaceIdOverride?: number | null
}

const FileExplorer = forwardRef(function FileExplorer(
  {
    workspace,
    onWorkspaceChange,
    fileStates,
    expandedDirs,
    onToggleFile,
    onToggleExpand,
    onClearSelections,
    onFilePathsChange,
    onDirPathsChange,
    featureTags,
    onFeatureToggle,
    refreshTrigger,
    graphEventTick = 0,
    graphBuilding = false,
    workspaceIdOverride = null
  }: FileExplorerProps,
  ref: ForwardedRef<FileExplorerHandle>
): React.JSX.Element {
  const [tree, setTree] = useState<FileNode[]>([])
  const [loading, setLoading] = useState(false)
  const [prevWorkspace, setPrevWorkspace] = useState<string | null>(workspace)
  const [search, setSearch] = useState('')
  const [contentMatches, setContentMatches] = useState<Set<string>>(new Set())
  const [searchLoading, setSearchLoading] = useState(false)
  const [focusedPath, setFocusedPath] = useState<string | null>(null)
  const [showWorkspaceList, setShowWorkspaceList] = useState(false)
  const [workspaceList, setWorkspaceList] = useState<
    Array<{ id: number; path: string; lastOpened: number; features: number }>
  >([])
  const [showDirBrowser, setShowDirBrowser] = useState(false)
  const [dirBrowserPath, setDirBrowserPath] = useState<string | null>(null)
  const [dirBrowserParent, setDirBrowserParent] = useState<string | null>(null)
  const [dirBrowserDirs, setDirBrowserDirs] = useState<Array<{ name: string; path: string }>>([])
  const [dirBrowserLoading, setDirBrowserLoading] = useState(false)
  const [footerExpanded, setFooterExpanded] = useState(false)

  const workspaceListRef = useRef<HTMLDivElement>(null)
  const headerRef = useRef<HTMLDivElement>(null)
  const debounceRef = useRef<ReturnType<typeof setTimeout> | undefined>(undefined)
  const cancelRef = useRef(false)
  const onFilePathsChangeRef = useRef(onFilePathsChange)
  onFilePathsChangeRef.current = onFilePathsChange
  const onDirPathsChangeRef = useRef(onDirPathsChange)
  onDirPathsChangeRef.current = onDirPathsChange
  const filePathSetRef = useRef<Set<string>>(new Set())
  const selectablePathsRef = useRef<Set<string>>(new Set())
  const onToggleFileRef = useRef(onToggleFile)
  onToggleFileRef.current = onToggleFile
  const searchInputRef = useRef<HTMLInputElement>(null)
  const { workspaceId } = useWorkspace()

  useImperativeHandle(
    ref,
    () => ({
      focusSearch: () => searchInputRef.current?.focus()
    }),
    []
  )

  if (workspace !== prevWorkspace) {
    setPrevWorkspace(workspace)
    setFocusedPath(null)
    if (workspace === null) {
      setTree([])
      setLoading(false)
    } else {
      setLoading(true)
    }
  }

  const skipFetchRef = useRef(false)

  useEffect(() => {
    if (!workspace || workspaceId == null) {
      queueMicrotask(() => {
        onFilePathsChangeRef.current(new Set())
      })
      return
    }

    if (skipFetchRef.current) {
      skipFetchRef.current = false
      return
    }

    let cancelled = false

    const processFiles = (files: FileNode[]): void => {
      if (cancelled) return
      const relativized = relativizeTree(files, workspace)
      const sorted = sortTree(relativized)
      setTree(sorted)
      const { filePaths, dirPaths, selectablePaths } = collectAllPaths(sorted)
      selectablePathsRef.current = selectablePaths
      onFilePathsChangeRef.current(filePaths)
      onDirPathsChangeRef.current(dirPaths)
          apiPost('/workspace/prune-state', {
      WorkspaceId: workspaceId,
      ValidFilePaths: Array.from(filePaths),
      ValidDirPaths: Array.from(dirPaths)
    }).catch((e) => console.error('Failed to prune workspace state:', e))
    }

    apiPost<FileNode[]>('/workspace/fs/read-directory', { WorkspaceId: workspaceId, RelativeDir: '' })
      .then((files) => {
        if (cancelled) return
        processFiles(files)
        setLoading(false)
      })
      .catch((e) => {
        console.error('Failed to read directory:', e)
        if (!cancelled) setLoading(false)
      })

    return () => {
      cancelled = true
    }
  }, [workspace, workspaceId, refreshTrigger])

  const browseDirectory = useCallback(async (path?: string) => {
    setDirBrowserLoading(true)
    try {
          const result = await apiPost<{
      path: string
      parent: string | null
      directories: Array<{ name: string; path: string }>
    }>('/workspace/fs/browse', { Path: path ?? null })
      setDirBrowserPath(result.path)
      setDirBrowserParent(result.parent)
      setDirBrowserDirs(result.directories)
    } catch (e) {
      console.error('Failed to browse directory:', e)
    } finally {
      setDirBrowserLoading(false)
    }
  }, [])

  const handleOpenWorkspace = async (): Promise<void> => {
    if (window.electronAPI?.openFolder) {
      const path = await window.electronAPI.openFolder()
      if (path) onWorkspaceChange(path)
    }
  }

  const toggleWorkspaceList = useCallback(() => {
    setShowWorkspaceList((prev) => {
      if (!prev) {
        apiGet<Array<{ id: number; path: string; lastOpened: number; features: number }>>(
          '/workspace/list'
        )
          .then((list) => {
            setWorkspaceList(list)
          })
          .catch((e) => console.error('Failed to get workspaces:', e))
      }
      return !prev
    })
  }, [])

  useEffect(() => {
    if (!showWorkspaceList) return
    const handleClickOutside = (e: MouseEvent): void => {
      const target = e.target as Node
      if (
        workspaceListRef.current &&
        !workspaceListRef.current.contains(target) &&
        headerRef.current &&
        !headerRef.current.contains(target)
      ) {
        setShowWorkspaceList(false)
      }
    }
    document.addEventListener('mousedown', handleClickOutside)
    return () => document.removeEventListener('mousedown', handleClickOutside)
  }, [showWorkspaceList])

  const handleSelectWorkspace = useCallback(
    (path: string) => {
      setShowWorkspaceList(false)
      const normalize = (p: string): string =>
        p.length > 1 && (p.endsWith('/') || p.endsWith('\\')) ? p.slice(0, -1) : p
      if (normalize(path) !== normalize(workspace ?? '')) {
        onWorkspaceChange(path)
      }
    },
    [workspace, onWorkspaceChange]
  )

  const handleCancelLoad = (): void => {
    onWorkspaceChange(null)
  }

  const filePathSet = useMemo(() => collectAllPaths(tree).filePaths, [tree])
  filePathSetRef.current = filePathSet
  const fileCount = filePathSet.size

  const checkedCount = useMemo(() => {
    let count = 0
    fileStates.forEach((_, p) => {
      if (filePathSet.has(p)) count++
    })
    return count
  }, [filePathSet, fileStates])

  const handleSearchChange = useCallback(
    (value: string) => {
      setSearch(value)
      const q = value.trim().toLowerCase()

      if (!q || !workspace || workspaceId == null) {
        setContentMatches(new Set())
        setSearchLoading(false)
        cancelRef.current = true
        clearTimeout(debounceRef.current)
        return
      }

      setSearchLoading(true)
      cancelRef.current = false
      clearTimeout(debounceRef.current)

      debounceRef.current = setTimeout(async () => {
        try {
                  const results: string[] = await apiPost('/workspace/fs/search-file-content', {
          WorkspaceId: workspaceId,
          RelativePaths: Array.from(filePathSet),
          Query: q
        })
          if (!cancelRef.current) {
            setContentMatches(new Set(results))
            setSearchLoading(false)
          }
        } catch (e) {
          console.error('File content search failed', e)
          if (!cancelRef.current) setSearchLoading(false)
        }
      }, 300)
    },
    [workspace, workspaceId, filePathSet]
  )

  useEffect(() => {
    return () => {
      cancelRef.current = true
      clearTimeout(debounceRef.current)
    }
  }, [])

  useEffect(() => {
    const normalize = (p: string): string => p.replace(/\\/g, '/')

    const handler = (e: Event): void => {
      const detail = (e as CustomEvent).detail as
        | {
            path: string
            matched?: boolean
          }
        | undefined
      if (!detail?.path) return

      const currentFilePaths = filePathSetRef.current
      const currentOnToggle = onToggleFileRef.current
      const ws = workspace
      if (!ws) return

      // Normalize incoming path to relative
      let targetRaw = detail.path
      let target = normalize(targetRaw)
      // Strip workspace prefix if present
      if (target.startsWith(normalize(ws))) {
        target = target.substring(normalize(ws).length)
        if (target.startsWith('/')) target = target.substring(1)
      }
      if (target.startsWith('/')) target = target.substring(1)

      const found = (matchedPath: string): void => {
        if (!selectablePathsRef.current.has(matchedPath)) return
        currentOnToggle([matchedPath], true)
        detail.matched = true
      }

      // 1. Exact match against relative paths
      if (currentFilePaths.has(target)) {
        found(target)
        return
      }

      // 2. Normalized exact match
      for (const p of currentFilePaths) {
        if (normalize(p) === target) {
          found(p)
          return
        }
      }

      // 3. Suffix match
      const targetWithSlash = target.startsWith('/') ? target : `/${target}`
      let bestMatch: string | null = null
      let bestLen = -1
      for (const p of currentFilePaths) {
        const norm = normalize(p)
        if (norm === target || norm.endsWith(targetWithSlash) || norm.endsWith('/' + target)) {
          if (norm.length > bestLen) {
            bestMatch = p
            bestLen = norm.length
          }
        }
      }
      if (bestMatch) {
        found(bestMatch)
        return
      }

      // 4. Basename match as last resort
      const baseName = target.split('/').pop()?.toLowerCase()
      if (baseName) {
        const candidates: string[] = []
        for (const p of currentFilePaths) {
          if (p.split(/[/\\]/).pop()?.toLowerCase() === baseName) {
            candidates.push(p)
          }
        }
        if (candidates.length === 1) {
          found(candidates[0])
          return
        }
        if (candidates.length > 1) {
          const targetParts = target.split('/').slice(0, -1)
          let best: string | null = null
          let bestScore = -1
          for (const c of candidates) {
            const cn = normalize(c)
            let score = 0
            for (const part of targetParts) {
              if (cn.includes(part)) score++
            }
            if (score > bestScore) {
              bestScore = score
              best = c
            }
          }
          if (best) {
            found(best)
          }
        }
      }
    }

    window.addEventListener('file-include-add', handler)
    return () => {
      window.removeEventListener('file-include-add', handler)
    }
  }, [workspace])

  const filteredTree = useMemo(() => {
    const q = search.trim().toLowerCase()
    return filterTree(tree, q, contentMatches)
  }, [tree, search, contentMatches])

  const scrollRef = useRef<HTMLDivElement>(null)

  const structure = useMemo(
    () => flattenStructure(filteredTree, expandedDirs),
    [filteredTree, expandedDirs]
  )

  const flatNodes = useMemo(() => annotateStructure(structure, fileStates), [structure, fileStates])

  const focusedIndex = useMemo(
    () => (focusedPath ? flatNodes.findIndex((n) => n.node.path === focusedPath) : -1),
    [flatNodes, focusedPath]
  )

  const rowVirtualizer = useVirtualizer({
    count: flatNodes.length,
    getScrollElement: () => scrollRef.current,
    estimateSize: () => 20,
    overscan: 10
  })

  const handleTreeKeyDown = useCallback(
    (e: React.KeyboardEvent<HTMLDivElement>) => {
      if (flatNodes.length === 0) return
      const currentIndex = focusedIndex >= 0 ? focusedIndex : 0
      const scrollTo = (index: number): void => {
        rowVirtualizer.scrollToIndex(index, { align: 'auto' })
      }

      switch (e.key) {
        case 'ArrowDown': {
          e.preventDefault()
          const next = Math.min(currentIndex + 1, flatNodes.length - 1)
          setFocusedPath(flatNodes[next].node.path)
          scrollTo(next)
          break
        }
        case 'ArrowUp': {
          e.preventDefault()
          const prev = Math.max(currentIndex - 1, 0)
          setFocusedPath(flatNodes[prev].node.path)
          scrollTo(prev)
          break
        }
        case 'ArrowRight': {
          e.preventDefault()
          const node = flatNodes[currentIndex]
          if (node.hasChildren && !node.isOpen) {
            onToggleExpand(node.node.path, true)
          } else if (node.hasChildren && node.isOpen && currentIndex + 1 < flatNodes.length) {
            const next = currentIndex + 1
            setFocusedPath(flatNodes[next].node.path)
            scrollTo(next)
          }
          break
        }
        case 'ArrowLeft': {
          e.preventDefault()
          const node = flatNodes[currentIndex]
          if (node.hasChildren && node.isOpen) {
            onToggleExpand(node.node.path, false)
          } else {
            const currentLevel = node.level
            for (let i = currentIndex - 1; i >= 0; i--) {
              if (flatNodes[i].level < currentLevel) {
                setFocusedPath(flatNodes[i].node.path)
                scrollTo(i)
                break
              }
            }
          }
          break
        }
        case ' ':
        case 'Enter': {
          e.preventDefault()
          const node = flatNodes[currentIndex]
          if (node.node.leafPaths.length > 0) {
            onToggleFile(node.node.leafPaths, node.checkState !== 'checked')
          }
          break
        }
        case 'Home': {
          e.preventDefault()
          setFocusedPath(flatNodes[0].node.path)
          scrollTo(0)
          break
        }
        case 'End': {
          e.preventDefault()
          const last = flatNodes.length - 1
          setFocusedPath(flatNodes[last].node.path)
          scrollTo(last)
          break
        }
      }
    },
    [flatNodes, focusedIndex, onToggleExpand, onToggleFile, rowVirtualizer]
  )

  if (!workspace) {
    return (
      <div className="explorer-empty">
        <FolderBig className="explorer-empty-icon" size={48} strokeWidth={1.25} />
        <p>No folder opened</p>
        <button onClick={handleOpenWorkspace}>Open Workspace</button>
      </div>
    )
  }

  return (
    <div className="file-explorer">
      <div className="explorer-header" ref={headerRef} onClick={toggleWorkspaceList}>
        <div className="explorer-header-left">
          <span className="explorer-header-title">{workspace.split(/[/\\]/).pop()}</span>
          <span className="explorer-count">
            {checkedCount}/{fileCount}
          </span>
          <History size={12} className="explorer-header-history" />
        </div>
        <div className="explorer-header-actions">
          {!loading && (
            <button
              onClick={(e) => {
                e.stopPropagation()
                onClearSelections()
              }}
              title="Clear selections"
            >
              <Eraser size={14} strokeWidth={2} />
            </button>
          )}
          {loading ? (
            <button
              onClick={(e) => {
                e.stopPropagation()
                handleCancelLoad()
              }}
              title="Cancel loading"
            >
              <X size={14} strokeWidth={2} />
            </button>
          ) : (
            <button
              onClick={(e) => {
                e.stopPropagation()
                handleOpenWorkspace()
              }}
              title="Open Folder"
            >
              <FolderOpen size={14} strokeWidth={2} />
            </button>
          )}
        </div>
      </div>

      {showWorkspaceList && (
        <div className="explorer-workspace-list" ref={workspaceListRef}>
          {workspaceList.map((ws) => (
            <div
              key={ws.id}
              className={`explorer-workspace-item${ws.path === workspace || ws.path + '/' === workspace || ws.path === workspace + '/' ? ' explorer-workspace-item--active' : ''}`}
              onClick={() => handleSelectWorkspace(ws.path)}
              title={ws.path}
            >
              <Folder size={13} className="explorer-workspace-item-icon" />
              <span className="explorer-workspace-item-name">{ws.path.split(/[/\\]/).pop()}</span>
              <span className="explorer-workspace-item-path">{ws.path}</span>
            </div>
          ))}
        </div>
      )}

      <div className="explorer-search">
        <Search size={13} className="explorer-search-icon" />
        <input
          ref={searchInputRef}
          type="text"
          placeholder="Search files..."
          value={search}
          onChange={(e) => handleSearchChange(e.target.value)}
          className="explorer-search-input"
        />
        {searchLoading && <Loader2 size={12} className="animate-spin text-text-faint" />}
        {search && !searchLoading && (
          <button className="explorer-search-clear" onClick={() => setSearch('')} title="Clear">
            <X size={12} />
          </button>
        )}
      </div>

      {loading ? (
        <div className="explorer-skeleton">
          {Array.from({ length: 12 }).map((_, i) => (
            <div
              key={i}
              className="explorer-skeleton-row"
              style={{ paddingLeft: `${(i % 3) * 16 + 24}px` }}
            >
              <div className="explorer-skeleton-checkbox" />
              <div
                className="explorer-skeleton-bar"
                style={{ width: `${35 + ((i * 19) % 50)}%` }}
              />
            </div>
          ))}
        </div>
      ) : (
        <div ref={scrollRef} className="explorer-tree" tabIndex={0} onKeyDown={handleTreeKeyDown}>
          {flatNodes.length > 0 && (
            <div
              style={{
                height: `${rowVirtualizer.getTotalSize()}px`,
                width: '100%',
                position: 'relative'
              }}
            >
              {rowVirtualizer.getVirtualItems().map((virtualRow) => {
                const flatNode = flatNodes[virtualRow.index]
                return (
                  <div
                    key={flatNode.node.path}
                    style={{
                      position: 'absolute',
                      top: 0,
                      left: 0,
                      width: '100%',
                      height: `${virtualRow.size}px`,
                      transform: `translateY(${virtualRow.start}px)`
                    }}
                  >
                    <VirtualTreeNode
                      node={flatNode.node}
                      level={flatNode.level}
                      isOpen={flatNode.isOpen}
                      hasChildren={flatNode.hasChildren}
                      checkState={flatNode.checkState}
                      tags={flatNode.tags}
                      isFocused={flatNode.node.path === focusedPath}
                      onToggle={onToggleFile}
                      onToggleExpand={onToggleExpand}
                      onFocusNode={setFocusedPath}
                    />
                  </div>
                )
              })}
            </div>
          )}
        </div>
      )}

      {!loading && (
        <div className="explorer-footer">
          <div
            className="explorer-footer-bar"
            onClick={() => setFooterExpanded((prev) => !prev)}
            role="button"
            tabIndex={0}
            onKeyDown={(e) => {
              if (e.key === 'Enter' || e.key === ' ') {
                e.preventDefault()
                setFooterExpanded((prev) => !prev)
              }
            }}
          >
            <span className="explorer-footer-bar-label">
              Features
              <span className="explorer-footer-bar-count">
                {FEATURES.filter((f) => featureTags.has(f.bit)).length}/{FEATURES.length}
              </span>
            </span>
            <span className="explorer-footer-bar-indicator">
              {footerExpanded ? <ChevronDown size={12} /> : <ChevronRight size={12} />}
            </span>
          </div>
          {footerExpanded && (
            <div className="explorer-footer-features">
              <GraphStatusBadge
                workspaceId={workspaceIdOverride ?? workspaceId}
                graphEventTick={graphEventTick}
                graphBuilding={graphBuilding}
              />
              {FEATURES.map((f) => {
                const tag = featureTags.get(f.bit) ?? null
                return (
                  <div
                    key={f.bit}
                    className="explorer-footer-feature"
                    onClick={(e) => {
                      e.stopPropagation()
                      onFeatureToggle(f.bit, tag === null)
                    }}
                  >
                    <span className="tree-checkbox" onClick={(e) => e.stopPropagation()}>
                      <input
                        type="checkbox"
                        checked={tag !== null}
                        onChange={() => onFeatureToggle(f.bit, tag === null)}
                        disabled={!workspace}
                      />
                    </span>
                    <span>{f.label}</span>
                    {tag && (
                      <span className={`tree-tag tree-tag--${tag}`}>{tag}</span>
                    )}
                  </div>
                )
              })}
            </div>
          )}
        </div>
      )}

      {showDirBrowser && (
        <div className="dir-browser-overlay" onClick={() => setShowDirBrowser(false)}>
          <div className="dir-browser" onClick={(e) => e.stopPropagation()}>
            <div className="dir-browser-header">
              <span className="dir-browser-title">Open Workspace</span>
              <button onClick={() => setShowDirBrowser(false)}>
                <X size={14} />
              </button>
            </div>
            <div className="dir-browser-path">
              {dirBrowserParent && (
                <button
                  className="dir-browser-up"
                  onClick={() => browseDirectory(dirBrowserParent)}
                  title="Up"
                >
                  <ChevronRight size={14} style={{ transform: 'rotate(180deg)' }} />
                </button>
              )}
              <span className="dir-browser-current">{dirBrowserPath ?? '...'}</span>
            </div>
            <div className="dir-browser-list">
              {dirBrowserLoading ? (
                <div className="dir-browser-loading">
                  <Loader2 size={16} className="animate-spin" />
                </div>
              ) : dirBrowserDirs.length === 0 ? (
                <div className="dir-browser-empty">No subdirectories</div>
              ) : (
                dirBrowserDirs.map((d) => (
                  <div
                    key={d.path}
                    className="dir-browser-item"
                    onClick={() => browseDirectory(d.path)}
                  >
                    <Folder size={14} />
                    <span>{d.name}</span>
                  </div>
                ))
              )}
            </div>
            <div className="dir-browser-footer">
              <button onClick={() => setShowDirBrowser(false)}>Cancel</button>
              <button
                className="dir-browser-open"
                disabled={!dirBrowserPath}
                onClick={() => {
                  if (dirBrowserPath) {
                    setShowDirBrowser(false)
                    onWorkspaceChange(dirBrowserPath)
                  }
                }}
              >
                Open
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
})

export default memo(FileExplorer)