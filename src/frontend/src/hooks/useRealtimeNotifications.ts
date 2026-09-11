import { useMemo } from 'react'
import { useNotificationSocket, type NotificationHandlers } from './useNotificationSocket'

export interface RealtimeNotificationCallbacks {
  /** File system mutations + external file_changed watcher events */
  onFileTreeRefresh?: (data?: unknown) => void
  /** Workspace-level and context-level file state changes */
  onFileStateUpdate?: (data?: unknown) => void
  /** Directory expanded/collapsed state changes */
  onExpandedDirUpdate?: (data?: unknown) => void
  /** Chat context (session) CRUD and feature flag changes */
  onChatHistoryRefresh?: (data?: unknown) => void
  /** Message, variant, block, and file attachment changes within a context */
  onChatContentRefresh?: (data?: unknown) => void
  /** Prompt mode, session reset, paste acknowledgement */
  onPromptEngineEvent?: (data?: unknown) => void
  /** Settings saved */
  onSettingsReload?: (data?: unknown) => void
  /** Workspace deleted, all data cleared, state pruned, workspace touched/features */
  onFullReset?: (data?: unknown) => void
  /** Code graph (graphify) build/update lifecycle */
  onGraphUpdate?: (data?: unknown) => void
}

// --- Event type constants (mirroring backend NotificationEvents.cs) ---

// File System
const FILE_WRITTEN = 'file_written'
const FILE_DELETED = 'file_deleted'
const FILE_MOVED = 'file_moved'
const FILE_COPIED = 'file_copied'
const DIRECTORY_CREATED = 'directory_created'
const DIRECTORY_DELETED = 'directory_deleted'
const FILE_CHANGED = 'file_changed'

// File State (workspace-level)
const FILE_STATE_SET = 'file_state_set'
const FILE_STATE_REMOVED = 'file_state_removed'
const FILE_STATES_BATCH_SET = 'file_states_batch_set'
const FILE_STATES_BATCH_REMOVED = 'file_states_batch_removed'
const FILE_STATE_TOGGLED = 'file_state_toggled'
const FILE_STATES_CLEARED = 'file_states_cleared'

// Feature State (workspace-level)
const FEATURE_STATES_BATCH_SET = 'feature_states_batch_set'
const FEATURE_STATES_BATCH_REMOVED = 'feature_states_batch_removed'

// File State (context-level)
const CONTEXT_FILE_STATE_TOGGLED = 'context_file_state_toggled'
const CONTEXT_FILE_STATES_BATCH_SET = 'context_file_states_batch_set'
const CONTEXT_FILE_STATES_BATCH_REMOVED = 'context_file_states_batch_removed'
const CONTEXT_FILE_STATES_COPIED_TO_WORKSPACE = 'context_file_states_copied_to_workspace'
const WORKSPACE_FILE_STATES_COPIED_TO_CONTEXT = 'workspace_file_states_copied_to_context'

// Feature State (context-level)
const CONTEXT_FEATURE_STATES_BATCH_SET = 'context_feature_states_batch_set'
const CONTEXT_FEATURE_STATES_BATCH_REMOVED = 'context_feature_states_batch_removed'
const CONTEXT_FEATURE_STATES_COPIED_TO_WORKSPACE = 'context_feature_states_copied_to_workspace'
const WORKSPACE_FEATURE_STATES_COPIED_TO_CONTEXT = 'workspace_feature_states_copied_to_context'

// Expanded Dirs
const DIR_EXPANDED_SET = 'dir_expanded_set'
const DIR_EXPANDED_BATCH_SET = 'dir_expanded_batch_set'
const DIR_EXPANDED_CLEARED = 'dir_expanded_cleared'

// Chat Context
const CONTEXT_CREATED = 'chat_context_created'
const CONTEXT_UPDATED = 'chat_context_updated'
const CONTEXT_DELETED = 'chat_context_deleted'
const CONTEXT_FEATURES_UPDATED = 'chat_context_features_updated'

// Message
const MESSAGE_ADDED = 'message_added'
const MESSAGE_EDITED = 'message_edited'
const MESSAGE_DELETED = 'message_deleted'

// Variant
const VARIANT_SET_ACTIVE = 'variant_set_active'
const AI_VARIANT_CREATED = 'ai_variant_created'

// Message File
const FILES_ADDED_TO_MESSAGE = 'files_added_to_message'
const MESSAGE_FILE_DELETED = 'message_file_deleted'

// Block
const BLOCK_ADDED = 'block_added'
const BLOCK_UPDATED = 'block_updated'
const BLOCK_DELETED = 'block_deleted'
const BLOCK_APPLIED = 'block_applied'
const BLOCK_UNAPPLIED = 'block_unapplied'
const BLOCK_RUN = 'block_run'
const BLOCK_VERIFY_STATE_CHANGED = 'block_verify_state_changed'
const BATCH_BLOCKS_APPLIED = 'batch_blocks_applied'
const BATCH_BLOCKS_UNAPPLIED = 'batch_blocks_unapplied'
const BATCH_BLOCKS_RUN = 'batch_blocks_run'

// Prompt
const PROMPT_MODE_SET = 'prompt_mode_set'
const PROMPT_SESSION_RESET = 'prompt_session_reset'
const PASTE_ACKNOWLEDGED = 'paste_acknowledged'

// Settings
const SETTINGS_SAVED = 'settings_saved'

// Workspace
const WORKSPACE_TOUCHED = 'workspace_touched'
const WORKSPACE_DELETED = 'workspace_deleted'

// State maintenance
const WORKSPACE_STATE_PRUNED = 'workspace_state_pruned'
const ALL_DATA_CLEARED = 'all_data_cleared'

// Code Graph (graphify)
const GRAPH_BUILD_STARTED = 'graph_build_started'
const GRAPH_BUILD_FINISHED = 'graph_build_finished'
const GRAPH_BUILD_FAILED = 'graph_build_failed'
const GRAPH_UPDATED = 'graph_updated'

// --- Category groupings ---

const FILE_TREE_EVENTS: string[] = [
  FILE_WRITTEN,
  FILE_DELETED,
  FILE_MOVED,
  FILE_COPIED,
  DIRECTORY_CREATED,
  DIRECTORY_DELETED,
  FILE_CHANGED,
]

const FILE_STATE_EVENTS: string[] = [
    FILE_STATE_SET,
    FILE_STATE_REMOVED,
    FILE_STATES_BATCH_SET,
    FILE_STATES_BATCH_REMOVED,
    FILE_STATE_TOGGLED,
    FILE_STATES_CLEARED,
    FEATURE_STATES_BATCH_SET,
    FEATURE_STATES_BATCH_REMOVED,
    CONTEXT_FILE_STATE_TOGGLED,
    CONTEXT_FILE_STATES_BATCH_SET,
    CONTEXT_FILE_STATES_BATCH_REMOVED,
    CONTEXT_FILE_STATES_COPIED_TO_WORKSPACE,
    WORKSPACE_FILE_STATES_COPIED_TO_CONTEXT,
    CONTEXT_FEATURE_STATES_BATCH_SET,
    CONTEXT_FEATURE_STATES_BATCH_REMOVED,
    CONTEXT_FEATURE_STATES_COPIED_TO_WORKSPACE,
    WORKSPACE_FEATURE_STATES_COPIED_TO_CONTEXT,
    WORKSPACE_STATE_PRUNED,
    PASTE_ACKNOWLEDGED,
    MESSAGE_EDITED,
    VARIANT_SET_ACTIVE,
    AI_VARIANT_CREATED,
]

const EXPANDED_DIR_EVENTS: string[] = [
  DIR_EXPANDED_SET,
  DIR_EXPANDED_BATCH_SET,
  DIR_EXPANDED_CLEARED,
]

const CHAT_HISTORY_EVENTS: string[] = [
  CONTEXT_CREATED,
  CONTEXT_UPDATED,
  CONTEXT_DELETED,
  CONTEXT_FEATURES_UPDATED,
]

const CHAT_CONTENT_EVENTS: string[] = [
  MESSAGE_ADDED,
  MESSAGE_EDITED,
  MESSAGE_DELETED,
  VARIANT_SET_ACTIVE,
  AI_VARIANT_CREATED,
  FILES_ADDED_TO_MESSAGE,
  MESSAGE_FILE_DELETED,
  BLOCK_ADDED,
  BLOCK_UPDATED,
  BLOCK_DELETED,
  BLOCK_APPLIED,
  BLOCK_UNAPPLIED,
  BLOCK_RUN,
  BLOCK_VERIFY_STATE_CHANGED,
  BATCH_BLOCKS_APPLIED,
  BATCH_BLOCKS_UNAPPLIED,
  BATCH_BLOCKS_RUN,
]

const PROMPT_ENGINE_EVENTS: string[] = [
    PROMPT_MODE_SET,
    PROMPT_SESSION_RESET,
]

const SETTINGS_EVENTS: string[] = [
  SETTINGS_SAVED,
]

const FULL_RESET_EVENTS: string[] = [
  WORKSPACE_TOUCHED,
  WORKSPACE_DELETED,
  ALL_DATA_CLEARED,
]

const GRAPH_EVENTS: string[] = [
  GRAPH_BUILD_STARTED,
  GRAPH_BUILD_FINISHED,
  GRAPH_BUILD_FAILED,
  GRAPH_UPDATED,
]

function buildHandlers(callbacks: RealtimeNotificationCallbacks): NotificationHandlers {
  const handlerMap: Record<string, Array<(data?: unknown) => void>> = {}

  const bind = (events: string[], handler: ((data?: unknown) => void) | undefined) => {
    if (!handler) return
    for (const event of events) {
      if (!handlerMap[event]) {
        handlerMap[event] = []
      }
      handlerMap[event].push(handler)
    }
  }

  bind(FILE_TREE_EVENTS, callbacks.onFileTreeRefresh)
  bind(FILE_STATE_EVENTS, callbacks.onFileStateUpdate)
  bind(EXPANDED_DIR_EVENTS, callbacks.onExpandedDirUpdate)
  bind(CHAT_HISTORY_EVENTS, callbacks.onChatHistoryRefresh)
  bind(CHAT_CONTENT_EVENTS, callbacks.onChatContentRefresh)
  bind(PROMPT_ENGINE_EVENTS, callbacks.onPromptEngineEvent)
  bind(SETTINGS_EVENTS, callbacks.onSettingsReload)
  bind(FULL_RESET_EVENTS, callbacks.onFullReset)
  bind(GRAPH_EVENTS, callbacks.onGraphUpdate)

  const handlers: NotificationHandlers = {}
  for (const [event, fns] of Object.entries(handlerMap)) {
    if (fns.length === 1) {
      handlers[event] = fns[0]
    } else {
      handlers[event] = (data?: unknown) => {
        for (const fn of fns) {
          fn(data)
        }
      }
    }
  }

  const originalVerifyHandler = handlers[BLOCK_VERIFY_STATE_CHANGED]
  handlers[BLOCK_VERIFY_STATE_CHANGED] = (data?: unknown) => {
    const msg = data as { type?: string; data?: Record<string, unknown> } | undefined
    window.dispatchEvent(new CustomEvent('block-verify-state-changed', { detail: msg?.data }))
    originalVerifyHandler?.(data)
  }

  return handlers
}

export function useRealtimeNotifications(
  workspaceId: number | null,
  workspacePath: string | null,
  callbacks: RealtimeNotificationCallbacks
): void {
  const handlers = useMemo(
    () => buildHandlers(callbacks),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [
      callbacks.onFileTreeRefresh,
      callbacks.onFileStateUpdate,
      callbacks.onExpandedDirUpdate,
      callbacks.onChatHistoryRefresh,
      callbacks.onChatContentRefresh,
      callbacks.onPromptEngineEvent,
      callbacks.onSettingsReload,
      callbacks.onFullReset,
      callbacks.onGraphUpdate,
    ]
  )

  useNotificationSocket(workspaceId, workspacePath, handlers)
}