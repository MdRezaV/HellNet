import {apiGet, apiPost} from './apiClient'

export interface ChatModeInfo {
    id: string
    label: string
}

export interface AssistantBlockDto {
    id: number
    blockType: number
    orderIndex: number
    data: string
    searchText: string
    isApplied: boolean
    isExecuted: boolean
    verifyState?: number
    verifyMessage?: string | null
}

export interface UserMessageVariant {
    id: number
    role: number
    contextId?: number
    parentAssistantVariantId: number | null
    siblingIndex: number
    childCount: number
    isActive: boolean
    createdAt: number
    text: string
    featureStates?: Array<{ feature: number; tag: number }>
    files?: Array<{ id: number; relativePath: string; tag: number }>
}

export interface AssistantMessageVariant {
    id: number
    role: number
    contextId?: number
    parentUserVariantId: number
    siblingIndex: number
    childCount: number
    isActive: boolean
    createdAt: number
    blocks?: AssistantBlockDto[]
}

export type ConversationVariant = UserMessageVariant | AssistantMessageVariant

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
): Promise<{ contextId: number; variantId: number }> {
    return await apiPost<{ contextId: number; variantId: number }>('/chat/send-message', {
        WorkspaceId: workspaceId,
        UserMessage: userMessage,
        ContextId: contextId ?? null
    })
}

export async function fetchActiveConversation(contextId: number): Promise<ConversationVariant[]> {
    return apiGet<ConversationVariant[]>(`/chat/context/${contextId}/conversation`)
}

export async function fetchVariantSiblings(variantId: number, role: number): Promise<ConversationVariant[]> {
    return apiGet<ConversationVariant[]>(`/chat/variant/${variantId}/siblings?role=${role}`)
}

export async function setVariantActive(variantId: number, role: number): Promise<void> {
    await apiPost(`/chat/variant/${variantId}/set-active?role=${role}`, {})
}

export async function addAIVariant(
    userVariantId: number,
    workspaceId: number,
    rawText: string
): Promise<{ variantId: number }> {
    return apiPost<{ variantId: number }>('/chat/variant/add-ai', {
        UserVariantId: userVariantId,
        WorkspaceId: workspaceId,
        RawText: rawText
    })
}

export async function editUserVariantText(
    variantId: number,
    text: string
): Promise<{ variantId: number }> {
    return apiPost<{ variantId: number }>('/chat/variant/edit', {
        VariantId: variantId,
        Role: 0,
        Text: text
    })
}

export async function acknowledgePaste(workspaceId: number): Promise<void> {
    await apiPost('/prompt/acknowledge-paste', {WorkspaceId: workspaceId})
}

export async function resetPromptSession(workspaceId: number): Promise<void> {
    await apiPost('/prompt/reset-session', {WorkspaceId: workspaceId})
}

export async function setPromptMode(workspaceId: number, mode: number, contextId?: number | null): Promise<void> {
    await apiPost('/prompt/set-mode', {WorkspaceId: workspaceId, Mode: mode, ContextId: contextId ?? null})
}