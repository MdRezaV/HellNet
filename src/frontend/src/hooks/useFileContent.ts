import type { FileState } from '../utils/fileApply'

const NOT_FOUND: FileState = { exists: false, content: null }

export function useFileContent(_path: string): FileState | null {
  return NOT_FOUND
}