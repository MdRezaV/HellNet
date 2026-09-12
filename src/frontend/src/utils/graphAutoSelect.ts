import { apiPost } from './apiClient'

interface GraphQueryNode {
  sourceFile: string
}

interface GraphRankedFile {
  path: string
  score: number
  why: string
  matchedTerms?: string[]
}

interface GraphQueryResult {
  seeds: GraphQueryNode[]
  nodes: GraphQueryNode[]
  files?: string[]
  rankedFiles?: GraphRankedFile[]
  stale?: boolean
  lowConfidence?: boolean
}

const MAX_AUTO_SELECT_FILES = 20

export interface AutoSelectResult {
  paths: string[]
  stale: boolean
  lowConfidence: boolean
  whyByPath: Record<string, string>
}

export async function queryGraphFiles(workspaceId: number, text: string): Promise<string[]> {
  const result = await queryGraphFilesDetailed(workspaceId, text)
  return result.paths
}

export async function queryGraphFilesDetailed(workspaceId: number, text: string): Promise<AutoSelectResult> {
  const res = await apiPost<GraphQueryResult>('/graph/query', {
    WorkspaceId: workspaceId,
    Text: text.trim().slice(0, 2000)
  })
  const whyByPath: Record<string, string> = {}
  if (res.rankedFiles && res.rankedFiles.length > 0) {
    const paths = res.rankedFiles.slice(0, MAX_AUTO_SELECT_FILES).map((f) => {
      if (f?.why) whyByPath[f.path] = f.why
      return f.path
    })
    return { paths, stale: res.stale ?? false, lowConfidence: res.lowConfidence ?? false, whyByPath }
  }
  if (res.files && res.files.length > 0)
    return {
      paths: res.files.slice(0, MAX_AUTO_SELECT_FILES),
      stale: res.stale ?? false,
      lowConfidence: res.lowConfidence ?? false,
      whyByPath
    }
  const seen = new Set<string>()
  for (const n of [...(res.seeds ?? []), ...(res.nodes ?? [])]) {
    if (n?.sourceFile) seen.add(n.sourceFile)
    if (seen.size >= MAX_AUTO_SELECT_FILES) break
  }
  return { paths: [...seen], stale: res.stale ?? false, lowConfidence: res.lowConfidence ?? false, whyByPath }
}
