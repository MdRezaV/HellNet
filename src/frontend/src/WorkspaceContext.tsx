import { createContext, useContext } from 'react'

interface WorkspaceContextType {
  workspace: string | null
  workspaceId: number | null
  setWorkspaceId: (id: number | null) => void
}

export const WorkspaceContext = createContext<WorkspaceContextType>({
  workspace: null,
  workspaceId: null,
  setWorkspaceId: () => {}
})

export const useWorkspace = (): WorkspaceContextType => useContext(WorkspaceContext)
