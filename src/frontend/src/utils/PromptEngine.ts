import {apiGet, apiPost} from './apiClient'

export interface ChatModeInfo {
  id: string
  label: string
}

export async function fetchChatModes(): Promise<ChatModeInfo[]> {
  return apiGet<ChatModeInfo[]>('/prompt/modes')
}

export async function buildPrompt(
  workspaceId: number,
  contextId?: number | null
): Promise<{ prompt: string; contextId: number }> {
  return await apiPost<{ prompt: string; contextId: number }>('/prompt/build', {
    WorkspaceId: workspaceId,
    ContextId: contextId ?? null
  })
}

export async function sendMessage(
  workspaceId: number,
  userMessage: string,
  contextId?: number | null
): Promise<{ contextId: number; messageId: number }> {
  return await apiPost<{ contextId: number; messageId: number }>('/chat/send-message', {
    WorkspaceId: workspaceId,
    UserMessage: userMessage,
    ContextId: contextId ?? null
  })
}

export async function acknowledgePaste(workspaceId: number): Promise<void> {
  await apiPost('/prompt/acknowledge-paste', { WorkspaceId: workspaceId })
}

export async function resetPromptSession(workspaceId: number): Promise<void> {
  await apiPost('/prompt/reset-session', { WorkspaceId: workspaceId })
}

export async function setPromptMode(workspaceId: number, mode: number, contextId?: number | null): Promise<void> {
  await apiPost('/prompt/set-mode', { WorkspaceId: workspaceId, Mode: mode, ContextId: contextId ?? null })
}