import { apiPost } from './apiClient'

interface GraphQueryNode {
  sourceFile: string
}

interface GraphQueryResult {
  seeds: GraphQueryNode[]
  nodes: GraphQueryNode[]
}

const MAX_AUTO_SELECT_FILES = 20

export async function queryGraphFiles(workspaceId: number, text: string): Promise<string[]> {
  const res = await apiPost<GraphQueryResult>('/graph/query', {
    WorkspaceId: workspaceId,
    Text: text.trim().slice(0, 2000)
  })
  const seen = new Set<string>()
  for (const n of [...(res.seeds ?? []), ...(res.nodes ?? [])]) {
    if (n?.sourceFile) seen.add(n.sourceFile)
    if (seen.size >= MAX_AUTO_SELECT_FILES) break
  }
  return [...seen]
}
