export interface FileState {
  exists: boolean
  content: string | null
}

export const FILE_CACHE_MAX = 256

export const fileContentCache = new Map<string, Promise<FileState>>()

export function invalidateFileContentCache(workspaceId: number, path: string): void {
  fileContentCache.delete(`${workspaceId}::${path}`)
  window.dispatchEvent(new CustomEvent('file-content-invalidated', { detail: { workspaceId, path } }))
}

export function invalidateWorkspaceFileCache(workspaceId: number): void {
  for (const key of fileContentCache.keys()) {
    if (key.startsWith(`${workspaceId}::`)) {
      fileContentCache.delete(key)
    }
  }
  window.dispatchEvent(new CustomEvent('workspace-files-invalidated', { detail: { workspaceId } }))
}