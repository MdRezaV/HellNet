import { apiGet, apiPost } from './apiClient'

export interface FileContext {
  path: string
  content: string
}

export interface ChatModeInfo {
  id: string
  label: string
}

export async function fetchChatModes(): Promise<ChatModeInfo[]> {
  return apiGet<ChatModeInfo[]>('/prompt/modes')
}

export async function buildPrompt(
  userMessage: string,
  index: number,
  modeLabel: string,
  files: FileContext[] = [],
  dirStructure?: string,
  hellMd?: string | null
): Promise<string> {
  const result = await apiPost<{ prompt: string }>('/prompt/build', {
    userMessage,
    index,
    modeLabel,
    files,
    dirStructure: dirStructure ?? null,
    hellMd: hellMd ?? null
  })
  return result.prompt
}