import { apiGet, apiPost } from './apiClient'

export interface ChatModeInfo {
  id: string
  label: string
}

export async function fetchChatModes(): Promise<ChatModeInfo[]> {
  return apiGet<ChatModeInfo[]>('/prompt/modes')
}

export async function buildPrompt(
  workspaceId: number,
  userMessage: string
): Promise<string> {
  const result = await apiPost<{ prompt: string }>('/prompt/build', {
    WorkspaceId: workspaceId,
    UserMessage: userMessage
  })
  return result.prompt
}

export async function acknowledgePaste(workspaceId: number): Promise<void> {
  await apiPost('/prompt/acknowledge-paste', { WorkspaceId: workspaceId })
}

export async function resetPromptSession(workspaceId: number): Promise<void> {
  await apiPost('/prompt/reset-session', { WorkspaceId: workspaceId })
}

export async function setPromptMode(workspaceId: number, mode: number): Promise<void> {
  await apiPost('/prompt/set-mode', { WorkspaceId: workspaceId, Mode: mode })
}