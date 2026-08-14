import { normalizeLineEndings } from './markdownParser'
import { findLooseMatch } from './looseMatch'
import { apiPost } from './apiClient'

export interface ApplyResult {
  success: boolean
  error?: string
}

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

export async function readFile(workspaceId: number, path: string): Promise<FileState> {
  return apiPost<FileState>('/fs/read-file', { WorkspaceId: workspaceId, RelativePath: path })
}

export async function applyFileWrite(
  workspaceId: number,
  path: string,
  content: string
): Promise<ApplyResult> {
  try {
    return await apiPost<ApplyResult>('/fs/write-file', { WorkspaceId: workspaceId, RelativePath: path, Content: content })
  } catch (e) {
    console.error('Failed to write file:', e)
    return { success: false, error: String(e) }
  }
}

export async function applyFileReplace(
  workspaceId: number,
  path: string,
  oldCode: string,
  newCode: string
): Promise<ApplyResult> {
  try {
    const fileResult = await readFile(workspaceId, path)
    if (!fileResult.exists || fileResult.content === null) {
      return { success: false, error: 'File not found' }
    }
    const content = normalizeLineEndings(fileResult.content)
    const normalizedOldCode = normalizeLineEndings(oldCode)
    const normalizedNewCode = normalizeLineEndings(newCode)

    const exactIdx = content.indexOf(normalizedOldCode)
    if (exactIdx !== -1) {
      const newContent =
        content.slice(0, exactIdx) +
        normalizedNewCode +
        content.slice(exactIdx + normalizedOldCode.length)
      return applyFileWrite(workspaceId, path, newContent)
    }

    const loose = findLooseMatch(content, normalizedOldCode)
    if (loose) {
      const newContent =
        content.slice(0, loose.start) + normalizedNewCode + content.slice(loose.end)
      return applyFileWrite(workspaceId, path, newContent)
    }

    return { success: false, error: 'Search text not found in file' }
  } catch (e) {
    console.error('Failed to apply replace:', e)
    return { success: false, error: String(e) }
  }
}

export async function unapplyFileReplace(
  workspaceId: number,
  path: string,
  oldCode: string,
  newCode: string
): Promise<ApplyResult> {
  try {
    const fileResult = await readFile(workspaceId, path)
    if (!fileResult.exists || fileResult.content === null) {
      return { success: false, error: 'File not found' }
    }
    const content = normalizeLineEndings(fileResult.content)
    const normalizedOldCode = normalizeLineEndings(oldCode)
    const normalizedNewCode = normalizeLineEndings(newCode)

    const exactIdx = content.lastIndexOf(normalizedNewCode)
    if (exactIdx !== -1) {
      const newContent =
        content.slice(0, exactIdx) +
        normalizedOldCode +
        content.slice(exactIdx + normalizedNewCode.length)
      return applyFileWrite(workspaceId, path, newContent)
    }

    return { success: false, error: 'Applied text not found in file' }
  } catch (e) {
    console.error('Failed to unapply replace:', e)
    return { success: false, error: String(e) }
  }
}

export type ReplaceState = 'idle' | 'applied' | 'notFound'

let cachedLooseMatchContent: string | null = null
const cachedLooseMatchResults = new Map<string, boolean>()

function cachedFindLooseMatch(content: string, search: string): boolean {
  if (search.length > content.length) return false

  if (content !== cachedLooseMatchContent) {
    cachedLooseMatchContent = content
    cachedLooseMatchResults.clear()
  }

  const cached = cachedLooseMatchResults.get(search)
  if (cached !== undefined) return cached

  const result = Boolean(findLooseMatch(content, search))
  cachedLooseMatchResults.set(search, result)
  return result
}

/**
 * All string inputs must already be normalized via `normalizeLineEndings`.
 * Returns early on the first exact or loose match, skipping the expensive
 * `findLooseMatch` call when `indexOf` succeeds. Loose-match results are
 * memoized per content reference with a length-based fast-path rejection
 * to avoid redundant tokenization across re-renders.
 */
export function detectReplaceState(
  normalizedContent: string | null,
  exists: boolean,
  normalizedOldCode: string,
  normalizedNewCode: string
): ReplaceState {
  if (!exists || normalizedContent === null) return 'notFound'

  if (normalizedContent.indexOf(normalizedOldCode) !== -1) return 'idle'
  if (cachedFindLooseMatch(normalizedContent, normalizedOldCode)) return 'idle'

  if (normalizedContent.indexOf(normalizedNewCode) !== -1) return 'applied'
  if (cachedFindLooseMatch(normalizedContent, normalizedNewCode)) return 'applied'

  return 'notFound'
}

export async function applyFileMove(
  workspaceId: number,
  oldPath: string,
  newPath: string
): Promise<ApplyResult> {
  try {
    return await apiPost<ApplyResult>('/fs/move-file', { WorkspaceId: workspaceId, OldRelativePath: oldPath, NewRelativePath: newPath })
  } catch (e) {
    console.error('Failed to apply move:', e)
    return { success: false, error: String(e) }
  }
}

export async function applyFileDelete(workspaceId: number, path: string): Promise<ApplyResult> {
  try {
    return await apiPost<ApplyResult>('/fs/delete-file', { WorkspaceId: workspaceId, RelativePath: path })
  } catch (e) {
    console.error('Failed to delete file:', e)
    return { success: false, error: String(e) }
  }
}