import { apiGet, apiPost } from './apiClient'

export interface ChatModeInfo {
  id: string
  label: string
}

export async function fetchChatModes(): Promise<ChatModeInfo[]> {
  return apiGet<ChatModeInfo[]>('/prompt/modes')
}

export async function buildPrompt(
  workspacePath: string,
  userMessage: string,
  index: number,
  modeLabel: string
): Promise<string> {
  const result = await apiPost<{ prompt: string }>('/prompt/build', {
    workspacePath,
    userMessage,
    index,
    modeLabel
  })
  return result.prompt
}

export async function acknowledgePaste(workspacePath: string): Promise<void> {
  await apiPost('/prompt/acknowledge-paste', { workspacePath })
}

export async function setDirStructureTag(workspacePath: string, tag: string | null): Promise<void> {
  await apiPost('/prompt/set-dir-structure-tag', { workspacePath, tag })
}

export async function resetPromptSession(workspacePath: string): Promise<void> {
  await apiPost('/prompt/reset-session', { workspacePath })
}