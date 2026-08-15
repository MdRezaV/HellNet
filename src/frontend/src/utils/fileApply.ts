export interface FileState {
  exists: boolean
  content: string | null
}

export function invalidateFileContentCache(workspaceId: number, path: string): void {
  window.dispatchEvent(new CustomEvent('file-content-invalidated', { detail: { workspaceId, path } }))
}

export function invalidateWorkspaceFileCache(workspaceId: number): void {
  window.dispatchEvent(new CustomEvent('workspace-files-invalidated', { detail: { workspaceId } }))
}