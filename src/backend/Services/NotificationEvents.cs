namespace Hell.Backend.Services;

public static class NotificationEvents
{
    // Chat Context
    public const string ContextCreated = "chat_context_created";
    public const string ContextUpdated = "chat_context_updated";
    public const string ContextDeleted = "chat_context_deleted";
    public const string ContextFeaturesUpdated = "chat_context_features_updated";

    // Message
    public const string MessageAdded = "message_added";
    public const string MessageEdited = "message_edited";
    public const string MessageDeleted = "message_deleted";

    // Variant
    public const string VariantSetActive = "variant_set_active";
    public const string AIVariantCreated = "ai_variant_created";

    // Message File
    public const string FilesAddedToMessage = "files_added_to_message";
    public const string MessageFileDeleted = "message_file_deleted";

    // Block
    public const string BlockAdded = "block_added";
    public const string BlockUpdated = "block_updated";
    public const string BlockDeleted = "block_deleted";
    public const string BlockApplied = "block_applied";
    public const string BlockUnapplied = "block_unapplied";
    public const string BlockRun = "block_run";
    public const string BlockCleared = "block_cleared";
    public const string BlockMarkedApplied = "block_marked_applied";
    public const string BlockVerifyStateChanged = "block_verify_state_changed";
    public const string BatchBlocksApplied = "batch_blocks_applied";
    public const string BatchBlocksUnapplied = "batch_blocks_unapplied";
    public const string BatchBlocksRun = "batch_blocks_run";
    public const string ContextFileStateToggled = "context_file_state_toggled";
    public const string ContextFileStatesBatchSet = "context_file_states_batch_set";
    public const string ContextFileStatesBatchRemoved = "context_file_states_batch_removed";
    public const string ContextFileStatesCopiedToWorkspace = "context_file_states_copied_to_workspace";
    public const string WorkspaceFileStatesCopiedToContext = "workspace_file_states_copied_to_context";
    public const string ContextFeatureStatesBatchSet = "context_feature_states_batch_set";
    public const string ContextFeatureStatesBatchRemoved = "context_feature_states_batch_removed";
    public const string ContextFeatureStatesCopiedToWorkspace = "context_feature_states_copied_to_workspace";
    public const string WorkspaceFeatureStatesCopiedToContext = "workspace_feature_states_copied_to_context";

    // Workspace
    public const string WorkspaceTouched = "workspace_touched";
    public const string WorkspaceDeleted = "workspace_deleted";
    public const string WorkspaceFeaturesUpdated = "workspace_features_updated";

    // File State
    public const string FileStateSet = "file_state_set";
    public const string FileStateRemoved = "file_state_removed";
    public const string FileStatesBatchSet = "file_states_batch_set";
    public const string FileStatesBatchRemoved = "file_states_batch_removed";
    public const string FeatureStatesBatchSet = "feature_states_batch_set";
    public const string FeatureStatesBatchRemoved = "feature_states_batch_removed";
    public const string FileStateToggled = "file_state_toggled";
    public const string FileStatesCleared = "file_states_cleared";
    public const string DirExpandedSet = "dir_expanded_set";
    public const string DirExpandedBatchSet = "dir_expanded_batch_set";
    public const string DirExpandedCleared = "dir_expanded_cleared";
    public const string WorkspaceStatePruned = "workspace_state_pruned";
    public const string AllDataCleared = "all_data_cleared";

    // File System
    public const string FileWritten = "file_written";
    public const string FileDeleted = "file_deleted";
    public const string FileMoved = "file_moved";
    public const string FileCopied = "file_copied";
    public const string DirectoryCreated = "directory_created";
    public const string DirectoryDeleted = "directory_deleted";

    // Settings
    public const string SettingsSaved = "settings_saved";

    // Clipboard
    public const string ClipboardWritten = "clipboard_written";

    // Code Graph (graphify)
    public const string GraphBuildStarted = "graph_build_started";
    public const string GraphBuildFinished = "graph_build_finished";
    public const string GraphBuildFailed = "graph_build_failed";
    public const string GraphUpdated = "graph_updated";

    // Prompt
    public const string PromptModeSet = "prompt_mode_set";
    public const string PromptSessionReset = "prompt_session_reset";
    public const string PasteAcknowledged = "paste_acknowledged";
}