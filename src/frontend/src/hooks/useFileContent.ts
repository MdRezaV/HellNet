import { useEffect, useState } from 'react'
import { useWorkspace } from '../WorkspaceContext'
import { FILE_CACHE_MAX, fileContentCache, type FileState } from '../utils/fileApply'
import { apiPost } from '../utils/apiClient'

interface FileStateCache {
  data: FileState
  path: string
  workspaceId: number
}

const NO_WORKSPACE_STATE: FileState = { exists: false, content: null }

function normalizeContent(content: string | null): string | null {
  if (content === null) return null
  return content.replace(/\r\n/g, '\n')
}

export function useFileContent(path: string): FileState | null {
  const { workspaceId } = useWorkspace()
  const [cache, setCache] = useState<FileStateCache | null>(null)
  const [refreshKey, setRefreshKey] = useState(0)
  const [stableState, setStableState] = useState<FileState | null>(null)
  const [prevPath, setPrevPath] = useState(path)
  const [prevWorkspaceId, setPrevWorkspaceId] = useState(workspaceId)
  const [prevCache, setPrevCache] = useState<FileStateCache | null>(null)

  useEffect(() => {
    if (!workspaceId) return
    const handler = (e: Event): void => {
      const detail = (e as CustomEvent).detail as { workspaceId: number; path: string }
      if (detail.workspaceId === workspaceId && detail.path === path) {
        setRefreshKey((k) => k + 1)
      }
    }
    const wsHandler = (e: Event): void => {
      const detail = (e as CustomEvent).detail as { workspaceId: number }
      if (detail.workspaceId === workspaceId) {
        setRefreshKey((k) => k + 1)
      }
    }
    window.addEventListener('file-content-invalidated', handler)
    window.addEventListener('workspace-files-invalidated', wsHandler)
    return () => {
      window.removeEventListener('file-content-invalidated', handler)
      window.removeEventListener('workspace-files-invalidated', wsHandler)
    }
  }, [workspaceId, path])

  useEffect(() => {
    if (!workspaceId) return
    const cacheKey = `${workspaceId}::${path}`
    let cancelled = false

    const existingPromise = fileContentCache.get(cacheKey)
    if (existingPromise) {
      existingPromise.then((result) => {
        if (!cancelled) setCache({ data: result, path, workspaceId })
      })
    } else {
      const promise = apiPost<FileState>('/workspace/fs/read-file', { WorkspaceId: workspaceId, RelativePath: path }).catch(
        (e) => {
          console.error(`Failed to read file ${path}:`, e)
          return { exists: false, content: null }
        }
      )
      if (fileContentCache.size >= FILE_CACHE_MAX) {
        const firstKey = fileContentCache.keys().next().value
        if (firstKey !== undefined) fileContentCache.delete(firstKey)
      }
      fileContentCache.set(cacheKey, promise)
      promise.then((result) => {
        if (!cancelled) setCache({ data: result, path, workspaceId })
      })
    }

    return () => {
      cancelled = true
    }
  }, [workspaceId, path, refreshKey])

  if (path !== prevPath || workspaceId !== prevWorkspaceId) {
    setPrevPath(path)
    setPrevWorkspaceId(workspaceId)
    setStableState(null)
    setPrevCache(null)
  } else if (cache !== prevCache) {
    setPrevCache(cache)
    if (!cache || cache.path !== path || cache.workspaceId !== workspaceId) {
      setStableState(null)
    } else {
      const next = cache.data
      setStableState((prev) => {
        const isSame =
          prev === next ||
          (prev !== null &&
            prev.exists === next.exists &&
            (prev.content === next.content ||
              normalizeContent(prev.content) === normalizeContent(next.content)))
        return isSame ? prev : next
      })
    }
  }

  if (!workspaceId) {
    return NO_WORKSPACE_STATE
  }

  if (!cache || cache.path !== path || cache.workspaceId !== workspaceId) {
    return null
  }

  return stableState
}