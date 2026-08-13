import React, { useCallback, useEffect, useRef, useState } from 'react'
import FileExplorer, { type FileExplorerHandle, type FileTag } from './components/FileExplorer'
import AIChat, { type AIChatHandle, type ChatMessage } from './components/AIChat'
import StatusBar from './components/StatusBar'
import Settings from './components/Settings'
import { WorkspaceContext } from './WorkspaceContext'
import { useLoading } from './LoadingContext'
import { useResizableLayout } from './hooks/useResizableLayout'
import { invalidateWorkspaceFileCache } from './utils/fileApply'
import { resetPreprocessCache } from './utils/markdownParser'
import {
  fetchChatModes,
  acknowledgePaste,
  resetPromptSession,
  type ChatModeInfo
} from './utils/PromptEngine'
import { useGlobalShortcuts } from './hooks/useGlobalShortcuts'
import { useSettings } from './SettingsContext'
import ChatHistory, { type ChatHistoryHandle } from './components/ChatHistory'
import { FileIncludeProvider } from './components/markdown/ApplyAll'
import Whip from './components/Whip'
import { apiPost, apiGet } from './utils/apiClient'
import { useRealtimeNotifications } from './hooks/useRealtimeNotifications'

type FileStates = Map<string, FileTag>

function App(): React.JSX.Element {
  const { leftWidth, rightWidth, layoutRef, startResizeLeft, startResizeRight } =
    useResizableLayout()
  const { withLoading } = useLoading()
  const { settings, reloadSettings } = useSettings()
  const [workspace, setWorkspace] = useState<string | null>(null)
  const [workspaceId, setWorkspaceId] = useState<number | null>(null)
  const [fileStates, setFileStates] = useState<FileStates>(new Map())
  const [expandedDirs, setExpandedDirs] = useState<Set<string>>(new Set())
  const [filePaths, setFilePaths] = useState<Set<string>>(new Set())
  const [allDirPaths, setAllDirPaths] = useState<Set<string>>(new Set())
  const [featureTags, setFeatureTags] = useState<Map<number, FileTag>>(new Map())
  const [workspaceFeatures, setWorkspaceFeatures] = useState<number>(0)
  const [activeChatId, setActiveChatId] = useState<string | null>(null)
  const [chatHistoryKey, setChatHistoryKey] = useState(0)
  const [showSettings, setShowSettings] = useState(false)
  const [whipActive, setWhipActive] = useState(false)
  const [chatModes, setChatModes] = useState<ChatModeInfo[]>([])
  const [fileRefreshKey, setFileRefreshKey] = useState(0)

  const chatRef = useRef<AIChatHandle>(null)
  const fileExplorerRef = useRef<FileExplorerHandle>(null)
  const chatHistoryRef = useRef<ChatHistoryHandle>(null)
  const activeChatIdRef = useRef<string | null>(null)
  const fileStatesRef = useRef<FileStates>(new Map())
  const expandedDirsRef = useRef<Set<string>>(new Set())
  const featureTagsRef = useRef<Map<number, FileTag>>(new Map())
  const workspaceFeaturesRef = useRef<number>(0)
  const isNewChatRef = useRef(false)
  const persistedMsgCountRef = useRef(0)
  const isSwitchingChatRef = useRef(false)

  useEffect(() => {
    fetchChatModes()
      .then(setChatModes)
      .catch(() => {})
  }, [])

  useEffect(() => {
    activeChatIdRef.current = activeChatId
  }, [activeChatId])

  useEffect(() => {
    fileStatesRef.current = fileStates
  }, [fileStates])

  useEffect(() => {
    expandedDirsRef.current = expandedDirs
  }, [expandedDirs])

  useEffect(() => {
    featureTagsRef.current = featureTags
  }, [featureTags])

  useEffect(() => {
    workspaceFeaturesRef.current = workspaceFeatures
  }, [workspaceFeatures])

  const loadWorkspaceState = useCallback(async (wsId: number): Promise<void> => {
    try {
      const state: {
        fileStates: Array<{ relativePath: string; tag: number }>;
        expandedDirs: string[];
        featureStates: Array<{ feature: number; tag: number }>;
      } = await apiGet(`/workspace/${wsId}/state`)
      const wsInfo = await apiGet<{ id: number; path: string; lastOpened: number; features: number; mode: number }>(`/workspace/${wsId}`)
const newFeatures = wsInfo.features
      const modeMap = ['Coding', 'Planning', 'Initialize']
      const wsModeLabel = modeMap[wsInfo.mode] || 'Coding'
      chatRef.current?.setMode(wsModeLabel)
      setWorkspaceFeatures(newFeatures)
      const fsMap = new Map<string, FileTag>()
      const batchStates: Array<{ relativePath: string; tag: number }> = []
      for (const { relativePath, tag } of state.fileStates) {
        const normalizedTag: FileTag = 'PND'
        fsMap.set(relativePath, normalizedTag)
        if (tag !== 0) {
          batchStates.push({ relativePath, tag: 0 })
        }
      }
      if (batchStates.length > 0) {
        await apiPost('/workspace/file-state/batch-set', {
          WorkspaceId: wsId,
          States: batchStates.map((s) => ({ RelativePath: s.relativePath, Tag: s.tag }))
        })
      }
      const ftMap = new Map<number, FileTag>()
      const featureBatchStates: Array<{ feature: number; tag: number }> = []
      for (const { feature, tag } of state.featureStates ?? []) {
        ftMap.set(feature, 'PND')
        if (tag !== 0) {
          featureBatchStates.push({ feature, tag: 0 })
        }
      }
      if (featureBatchStates.length > 0) {
        await apiPost('/workspace/feature-state/batch-set', {
          WorkspaceId: wsId,
          States: featureBatchStates.map((s) => ({ Feature: s.feature, Tag: s.tag }))
        })
      }
      const expSet = new Set<string>(state.expandedDirs)
      setFileStates(fsMap)
      setExpandedDirs(expSet)
      setFeatureTags(ftMap)
      if (newFeatures !== wsInfo.features) {
        apiPost('/workspace/update-features', { WorkspaceId: wsId, Features: newFeatures }).catch(() => {})
      }
    } catch (e) {
      console.error('Failed to load workspace state:', e)
    }
  }, [])

  const handleWorkspaceChange = useCallback(
    async (path: string | null, { restore = true } = {}): Promise<void> => {
      await withLoading(async () => {
        try {
          console.info('Workspace changed:', path ?? '(none)')
          setActiveChatId(null)
          chatRef.current?.loadChat([])
          setWorkspace(path)
          setFilePaths(new Set())
          setAllDirPaths(new Set())
          if (path) {
            const touchResult = await apiPost<{ id: number }>('/workspace/touch', { Path: path })
            setWorkspaceId(touchResult.id)
            if (restore) {
              await loadWorkspaceState(touchResult.id)
            } else {
              setFileStates(new Map())
              setExpandedDirs(new Set())
              setFeatureTags(new Map<number, FileTag>([[1, 'PND'], [4, 'PND']]))
setWorkspaceFeatures(5)
apiPost('/workspace/update-features', { WorkspaceId: touchResult.id, Features: 5 }).catch(() => {})
            }
          } else {
            setWorkspaceId(null)
            setFileStates(new Map())
            setExpandedDirs(new Set())
            setFeatureTags(new Map<number, FileTag>([[1, 'PND'], [4, 'PND']]))
setWorkspaceFeatures(5)
          }
        } catch (e) {
          console.error('Failed to change workspace:', e)
        }
      })
    },
    [loadWorkspaceState, withLoading]
  )

  useEffect(() => {
    let cancelled = false
    withLoading(async () => {
      const res: { path: string | null } | null = await apiGet('/workspace/last')
      if (!cancelled && res && res.path) {
        await handleWorkspaceChange(res.path)
      }
    }).catch((e) => {
      console.warn('Failed to load last workspace', e)
    })
    return () => {
      cancelled = true
    }
  }, [handleWorkspaceChange, withLoading])

  const handleToggleFile = useCallback(
    (paths: string[], checked: boolean): void => {
      try {
        const filteredPaths = checked
          ? paths
          : paths.filter((p) => fileStatesRef.current.get(p) !== 'ADD')
        if (filteredPaths.length === 0) return
        setFileStates((prev) => {
          const next = new Map(prev)
          if (checked) {
            for (const p of filteredPaths) {
              if (!next.has(p)) next.set(p, 'PND')
            }
          } else {
            for (const p of filteredPaths) {
              next.delete(p)
            }
          }
          return next
        })
        if (workspaceId) {
          const ctxId = activeChatIdRef.current
          if (ctxId) {
            if (checked) {
              apiPost(`/chat/context/${ctxId}/file-state/batch-set`, {
                ContextId: parseInt(ctxId, 10),
                States: filteredPaths.map((p) => ({ RelativePath: p, Tag: 0 }))
              }).catch((e) => console.error('Failed to batch set file states:', e))
            } else {
              apiPost(`/chat/context/${ctxId}/file-state/batch-remove`, {
                ContextId: parseInt(ctxId, 10),
                RelativePaths: filteredPaths
              }).catch((e) => console.error('Failed to batch remove file states:', e))
            }
          } else {
            if (checked) {
              apiPost('/workspace/file-state/batch-set', {
                WorkspaceId: workspaceId,
                States: filteredPaths.map((p) => ({ RelativePath: p, Tag: 0 }))
              }).catch((e) => console.error('Failed to batch set file states:', e))
            } else {
              apiPost('/workspace/file-state/batch-remove', {
                WorkspaceId: workspaceId,
                RelativePaths: filteredPaths
              }).catch((e) => console.error('Failed to batch remove file states:', e))
            }
          }
        }
      } catch (e) {
        console.error('Failed to toggle file:', e)
      }
    },
    [workspaceId]
  )

  const handleToggleExpand = useCallback(
    (path: string, expanded: boolean): void => {
      try {
        setExpandedDirs((prev) => {
          const next = new Set(prev)
          if (expanded) next.add(path)
          else next.delete(path)
          return next
        })
        if (workspaceId) {
          apiPost('/workspace/dir-expanded/set', { WorkspaceId: workspaceId, RelativePath: path, Expanded: expanded }).catch(
            (e) => console.error('Failed to set dir expanded:', e)
          )
        }
      } catch (e) {
        console.error('Failed to toggle expand:', e)
      }
    },
    [workspaceId]
  )

  const handleClearSelections = useCallback(async (): Promise<void> => {
    try {
      if (!workspaceId) return
      const ctxId = activeChatIdRef.current
      if (ctxId) {
        setFileStates((prev) => {
          const next = new Map<string, FileTag>()
          const toRemove: string[] = []
          prev.forEach((state, path) => {
            if (state === 'ADD') {
              next.set(path, 'ADD')
            } else {
              toRemove.push(path)
            }
          })
          if (toRemove.length > 0) {
            apiPost(`/chat/context/${ctxId}/file-state/batch-remove`, {
              ContextId: parseInt(ctxId, 10),
              RelativePaths: toRemove
            }).catch((e) => console.error('Failed to batch remove file states:', e))
          }
          return next
        })
      } else {
        setFileStates((prev) => {
          const next = new Map<string, FileTag>()
          const toRemove: string[] = []
          prev.forEach((state, path) => {
            if (state === 'ADD') {
              next.set(path, 'ADD')
            } else {
              toRemove.push(path)
            }
          })
          if (toRemove.length > 0) {
            apiPost('/workspace/file-state/batch-remove', {
              WorkspaceId: workspaceId,
              RelativePaths: toRemove
            }).catch((e) => console.error('Failed to batch remove file states:', e))
          }
          return next
        })
      }
    } catch (e) {
      console.error('Failed to clear selections:', e)
    }
  }, [workspaceId])

  const handleFilePathsChange = useCallback((paths: Set<string>): void => {
    setFilePaths(paths)
  }, [])

  const handleDirPathsChange = useCallback((paths: Set<string>): void => {
    setAllDirPaths(paths)
  }, [])

  const handleOpenWorkspaceShortcut = useCallback(async (): Promise<void> => {
    try {
      const path = await window.electronAPI.openFolder()
      if (path) {
        await handleWorkspaceChange(path)
      }
    } catch (e) {
      console.error('Failed to open workspace:', e)
    }
  }, [handleWorkspaceChange])

  const handleFocusFileSearch = useCallback((): void => {
    fileExplorerRef.current?.focusSearch()
  }, [])

  const handleCollapseAll = useCallback((): void => {
    const currentExpanded = expandedDirsRef.current
    setExpandedDirs(new Set())
    if (workspaceId && currentExpanded.size > 0) {
      apiPost('/workspace/dir-expanded/batch-set', {
        WorkspaceId: workspaceId,
        Entries: [...currentExpanded].map((p) => ({ RelativePath: p, Expanded: false }))
      }).catch((e) => console.error('Failed to batch collapse dirs:', e))
    }
  }, [workspaceId])

  const handleExpandAll = useCallback((): void => {
    setExpandedDirs(new Set(allDirPaths))
    if (workspaceId && allDirPaths.size > 0) {
      apiPost('/workspace/dir-expanded/batch-set', {
        WorkspaceId: workspaceId,
        Entries: [...allDirPaths].map((p) => ({ RelativePath: p, Expanded: true }))
      }).catch((e) => console.error('Failed to batch expand dirs:', e))
    }
  }, [workspaceId, allDirPaths])

  const handleNavigateHistoryUp = useCallback((): void => {
    chatHistoryRef.current?.navigateUp()
  }, [])

  const handleNavigateHistoryDown = useCallback((): void => {
    chatHistoryRef.current?.navigateDown()
  }, [])

  const handleModeKey = useCallback((digit: number): void => {
    const index = digit - 1
    if (index < 0 || index >= chatModes.length) return
    const label = chatModes[index].label
    chatRef.current?.setMode(label)
  }, [chatModes])

  const isWelcomeScreen = useCallback((): boolean => {
    return (chatRef.current?.getMessages().length ?? 0) === 0
  }, [])

  const latestCopyFnRef = useRef<(() => Promise<void>) | undefined>(undefined)
  const latestPasteFnRef = useRef<(() => Promise<void>) | undefined>(undefined)

  useEffect(() => {
    latestCopyFnRef.current = async (): Promise<void> => {
      try {
        if (!workspaceId) return
        const success = await chatRef.current?.copyByIndex()
        if (!success) return
      } catch (e) {
        console.error('Failed to copy context:', e)
      }
    }
  }, [workspaceId])

  const handleCopy = useCallback(() => {
    latestCopyFnRef.current?.()
  }, [])

  const autoCopyRef = useRef(settings.autoCopy)
  useEffect(() => {
    autoCopyRef.current = settings.autoCopy
  }, [settings.autoCopy])

  const handleUserSend = useCallback(() => {
    if (autoCopyRef.current) {
      latestCopyFnRef.current?.()
    }
  }, [])

  const handleNewChat = useCallback(async (): Promise<void> => {
    isNewChatRef.current = true
    try {
      const ctxId = activeChatIdRef.current
      if (ctxId && workspaceId) {
        await apiPost(`/chat/context/${ctxId}/file-states/copy-to-workspace`, {
          ContextId: parseInt(ctxId, 10),
          WorkspaceId: workspaceId
        })
        await apiPost(`/chat/context/${ctxId}/feature-states/copy-to-workspace`, {
          ContextId: parseInt(ctxId, 10),
          WorkspaceId: workspaceId
        })
        await apiPost('/workspace/update-features', {
          WorkspaceId: workspaceId,
          Features: workspaceFeaturesRef.current
        })
      }
      resetPreprocessCache()
      chatRef.current?.loadChat([])
      setActiveChatId(null)
      persistedMsgCountRef.current = 0
      if (workspaceId) {
        resetPromptSession(workspaceId).catch((e) =>
          console.error('Failed to reset prompt session:', e)
        )
        await loadWorkspaceState(workspaceId)
      }
      setChatHistoryKey((k) => k + 1)
    } catch (e) {
      console.error('Failed to create new chat:', e)
    } finally {
      isNewChatRef.current = false
    }
  }, [workspaceId, loadWorkspaceState])

  const handleSelectChat = useCallback(
    async (id: string): Promise<void> => {
      await withLoading(async () => {
        isSwitchingChatRef.current = true
        try {
          resetPreprocessCache()
          chatRef.current?.loadChat([])
          setActiveChatId(null)
          activeChatIdRef.current = null
          await new Promise<void>((resolve) => setTimeout(resolve, 0))
          const contextId = parseInt(id, 10)
          const context = await apiGet<{
            id: number
            workspaceId: number
            mode: number
            subContextId: string | null
            subContextType: number
            features: number
          }>(`/chat/context/${contextId}`)

                  if (context) {
          const contextWsId = context.workspaceId
          if (contextWsId !== workspaceId) {
            setWorkspaceId(contextWsId)
            const ws = await apiGet<{ id: number; path: string; lastOpened: number; features: number; mode: number }>(`/workspace/${contextWsId}`)
            setWorkspace(ws.path)
            await loadWorkspaceState(ws.id)
          }

            setActiveChatId(id)
            activeChatIdRef.current = id

            const generation = ++fileStateFetchGeneration.current
            const fileStatesResult = await apiGet<Array<{ relativePath: string; tag: number }>>(`/chat/context/${contextId}/file-states`)
            if (generation !== fileStateFetchGeneration.current) return

            const fsMap = new Map<string, FileTag>()
            for (const { relativePath, tag } of fileStatesResult) {
              const normalizedTag: FileTag = tag === 2 ? 'ADD' : tag === 1 ? 'INQ' : 'PND'
              fsMap.set(relativePath, normalizedTag)
            }
            setFileStates(fsMap)

            const featureStatesResult = await apiGet<Array<{ feature: number; tag: number }>>(`/chat/context/${contextId}/feature-states`)
            if (generation !== fileStateFetchGeneration.current) return

            const ftMap = new Map<number, FileTag>()
            for (const { feature, tag } of featureStatesResult) {
              const normalizedTag: FileTag = tag === 2 ? 'ADD' : tag === 1 ? 'INQ' : 'PND'
              ftMap.set(feature, normalizedTag)
            }
            setFeatureTags(ftMap)

            setWorkspaceFeatures(context.features)

            const activePath = await apiGet<Array<{
              id: number
              role: number
              variants: Array<{
                isActive: boolean
                createdAt: number
                blocks: Array<{
                  id: number
                  blockType: number
                  data: string
                  searchText: string
                  isApplied: boolean
                  isExecuted: boolean
                }>
              }>
            }>>(`/chat/context/${contextId}/active-path`)

            const messages: ChatMessage[] = activePath.map((msg) => {
              if (!msg.variants || msg.variants.length === 0) return null

              const variants = msg.variants.map((v) => {
                const textBlocks = v.blocks.filter((b) => b.blockType === 0)
                const content = textBlocks.map((b) => {
                  try {
                    return JSON.parse(b.data).text || ''
                  } catch {
                    return ''
                  }
                }).join('\n')
                return {
                  content,
                  timestamp: new Date(v.createdAt),
                  blocks: v.blocks
                }
              })

              const activeIdx = msg.variants.findIndex((v) => v.isActive)

              return {
                id: String(msg.id),
                role: msg.role === 0 ? 'user' : 'assistant',
                variants,
                activeVariant: activeIdx >= 0 ? activeIdx : 0
              }
            }).filter(Boolean) as ChatMessage[]

            await new Promise<void>((resolve) => setTimeout(resolve, 0))
            const modeMap = ['Coding', 'Planning', 'Initialize']
            const modeLabel = modeMap[context.mode] || 'Coding'
            persistedMsgCountRef.current = messages.length
            chatRef.current?.loadChat(
              messages,
              modeLabel,
              id,
              context.subContextId || undefined
            )
          }
        } catch (e) {
          console.error('Failed to select chat:', e)
        } finally {
          isSwitchingChatRef.current = false
        }
      })
    },
    [workspaceId, loadWorkspaceState, withLoading]
  )

  useEffect(() => {
    latestPasteFnRef.current = async (): Promise<void> => {
      try {
        if (workspaceId) {
          invalidateWorkspaceFileCache(workspaceId)
        }
        await chatRef.current?.pasteAsAssistant()
        if (workspaceId) {
          await acknowledgePaste(workspaceId)
        }
      } catch (e) {
        console.error('Failed to paste:', e)
      }
    }
  }, [workspaceId])

  const handlePaste = useCallback(() => {
    latestPasteFnRef.current?.()
  }, [])

  const handleFeatureToggle = useCallback((feature: number, checked: boolean): void => {
    const currentTag = featureTagsRef.current.get(feature)
    if (currentTag === 'ADD') return

    setFeatureTags((prev) => {
      const next = new Map(prev)
      if (checked) {
        next.set(feature, 'PND')
      } else {
        next.delete(feature)
      }
      return next
    })

    if (workspaceId) {
      const newFeatures = checked
        ? (workspaceFeatures | feature)
        : (workspaceFeatures & ~feature)
      setWorkspaceFeatures(newFeatures)

      const ctxId = activeChatIdRef.current
      if (ctxId) {
        if (checked) {
          apiPost(`/chat/context/${ctxId}/feature-state/batch-set`, {
            ContextId: parseInt(ctxId, 10),
            States: [{ Feature: feature, Tag: 0 }]
          }).catch((e) => console.error('Failed to set feature state:', e))
        } else {
          apiPost(`/chat/context/${ctxId}/feature-state/batch-remove`, {
            ContextId: parseInt(ctxId, 10),
            Features: [feature]
          }).catch((e) => console.error('Failed to remove feature state:', e))
        }
        apiPost('/chat/context/update-features', { Id: parseInt(ctxId, 10), Features: newFeatures }).catch((e) =>
          console.error('Failed to sync features to context:', e)
        )
      } else {
        if (checked) {
          apiPost('/workspace/feature-state/batch-set', {
            WorkspaceId: workspaceId,
            States: [{ Feature: feature, Tag: 0 }]
          }).catch((e) => console.error('Failed to set feature state:', e))
        } else {
          apiPost('/workspace/feature-state/batch-remove', {
            WorkspaceId: workspaceId,
            Features: [feature]
          }).catch((e) => console.error('Failed to remove feature state:', e))
        }
        apiPost('/workspace/update-features', { WorkspaceId: workspaceId, Features: newFeatures }).catch((e) =>
          console.error('Failed to sync features:', e)
        )
      }
    }
  }, [workspaceId, workspaceFeatures])

  const dirStructureTag = featureTags.get(1) ?? null

  const handleDirStructureTagChange = useCallback((tag: FileTag | null) => {
    handleFeatureToggle(1, tag !== null)
  }, [handleFeatureToggle])

  const handleToggleWhip = useCallback(() => {
    setWhipActive((prev) => !prev)
  }, [])

  const handleFileTreeRefresh = useCallback(() => {
    setFileRefreshKey((k) => k + 1)
  }, [])

  const fileStateFetchGeneration = useRef(0)
const handleFileStateUpdate = useCallback(async () => {
  if (!workspaceId) return
  if (isSwitchingChatRef.current) return
  const generation = ++fileStateFetchGeneration.current
  try {
    const ctxId = activeChatIdRef.current
    if (ctxId) {
      const fileStatesResult = await apiGet<Array<{ relativePath: string; tag: number }>>(`/chat/context/${ctxId}/file-states`)
      if (generation !== fileStateFetchGeneration.current) return
      const fsMap = new Map<string, FileTag>()
      for (const { relativePath, tag } of fileStatesResult) {
        const normalizedTag: FileTag = tag === 2 ? 'ADD' : tag === 1 ? 'INQ' : 'PND'
        fsMap.set(relativePath, normalizedTag)
      }
      setFileStates(fsMap)

      const featureStatesResult = await apiGet<Array<{ feature: number; tag: number }>>(`/chat/context/${ctxId}/feature-states`)
      if (generation !== fileStateFetchGeneration.current) return
      const ftMap = new Map<number, FileTag>()
      for (const { feature, tag } of featureStatesResult) {
        const normalizedTag: FileTag = tag === 2 ? 'ADD' : tag === 1 ? 'INQ' : 'PND'
        ftMap.set(feature, normalizedTag)
      }
      setFeatureTags(ftMap)
    } else {
      const state: {
        fileStates: Array<{ relativePath: string; tag: number }>;
        expandedDirs: string[];
        featureStates: Array<{ feature: number; tag: number }>;
      } = await apiGet(`/workspace/${workspaceId}/state`)
      if (generation !== fileStateFetchGeneration.current) return
      const fsMap = new Map<string, FileTag>()
      for (const { relativePath, tag } of state.fileStates) {
        const normalizedTag: FileTag = tag === 2 ? 'ADD' : tag === 1 ? 'INQ' : 'PND'
        fsMap.set(relativePath, normalizedTag)
      }
      setFileStates(fsMap)

      const ftMap = new Map<number, FileTag>()
      for (const { feature, tag } of state.featureStates ?? []) {
        const normalizedTag: FileTag = tag === 2 ? 'ADD' : tag === 1 ? 'INQ' : 'PND'
        ftMap.set(feature, normalizedTag)
      }
      setFeatureTags(ftMap)
    }
  } catch (e) {
    console.error('Failed to refresh file states:', e)
  }
}, [workspaceId])

  const handleExpandedDirUpdate = useCallback(async () => {
    if (!workspaceId) return
    try {
      const state: { fileStates: Array<{ relativePath: string; tag: number }>; expandedDirs: string[] } =
        await apiGet(`/workspace/${workspaceId}/state`)
      setExpandedDirs(new Set(state.expandedDirs))
    } catch (e) {
      console.error('Failed to refresh expanded dirs:', e)
    }
  }, [workspaceId])

  const handleChatHistoryRefresh = useCallback(() => {
    setChatHistoryKey((k) => k + 1)
  }, [])

    const handleContextResolved = useCallback(async (contextId: string): Promise<void> => {
    setActiveChatId(contextId)
    activeChatIdRef.current = contextId
    setChatHistoryKey((k) => k + 1)
    if (workspaceId) {
      try {
        await apiPost(`/chat/context/${contextId}/file-states/copy-from-workspace`, {
          ContextId: parseInt(contextId, 10),
          WorkspaceId: workspaceId
        })
        await apiPost(`/chat/context/${contextId}/feature-states/copy-from-workspace`, {
          ContextId: parseInt(contextId, 10),
          WorkspaceId: workspaceId
        })
        await apiPost('/chat/context/update-features', {
          Id: parseInt(contextId, 10),
          Features: workspaceFeaturesRef.current
        })
        setFileStates((prev) => {
          const next = new Map(prev)
          for (const [k, v] of next) {
            if (v === 'PND') next.set(k, 'INQ')
          }
          return next
        })
        setFeatureTags((prev) => {
          const next = new Map(prev)
          for (const [k, v] of next) {
            if (v === 'PND') next.set(k, 'INQ')
          }
          return next
        })
      } catch (e) {
        console.error('Failed to copy workspace file states to context:', e)
      }
    }
  }, [workspaceId])

  const handleMessagesChange = useCallback(
    (msgs: ChatMessage[], _modeLabel: string, _task: string): void => {
      if (!workspaceId || msgs.length === 0) return
      if (msgs.length <= persistedMsgCountRef.current) return
      persistedMsgCountRef.current = msgs.length
    },
    [workspaceId]
  )

  const handlePromptEngineEvent = useCallback(() => {
    fetchChatModes()
      .then(setChatModes)
      .catch(() => {})
  }, [])

  const handleFullReset = useCallback(async () => {
    if (!workspaceId) return
    await loadWorkspaceState(workspaceId)
  }, [workspaceId, loadWorkspaceState])

  useRealtimeNotifications(workspaceId, {
    onFileTreeRefresh: handleFileTreeRefresh,
    onFileStateUpdate: handleFileStateUpdate,
    onExpandedDirUpdate: handleExpandedDirUpdate,
    onChatHistoryRefresh: handleChatHistoryRefresh,
    onPromptEngineEvent: handlePromptEngineEvent,
    onSettingsReload: reloadSettings,
    onFullReset: handleFullReset,
  })

  useEffect(() => {
    if (whipActive) {
      document.body.classList.add('whip-active')
    } else {
      document.body.classList.remove('whip-active')
    }
    return () => {
      document.body.classList.remove('whip-active')
    }
  }, [whipActive])

  useGlobalShortcuts({
    onNewChat: handleNewChat,
    onOpenWorkspace: handleOpenWorkspaceShortcut,
    onFocusFileSearch: handleFocusFileSearch,
    onClearSelections: handleClearSelections,
    onCollapseAll: handleCollapseAll,
    onExpandAll: handleExpandAll,
    onNavigateHistoryUp: handleNavigateHistoryUp,
    onNavigateHistoryDown: handleNavigateHistoryDown,
    onCopy: handleCopy,
    onPaste: handlePaste,
    onToggleWhip: handleToggleWhip,
    onModeKey: handleModeKey,
    isWelcomeScreen
  })

  useEffect(() => {
    const handleTaskRun = async (e: Event): Promise<void> => {
      const detail = (e as CustomEvent).detail as {
        files: string[]
        description: string
        taskId: string
      }
      if (!detail || !workspaceId) return
      const { files: taskFiles, description } = detail
      // 1. Match files
      const matchedPaths: string[] = []
      for (const tf of taskFiles) {
        const normTf = tf.replace(/\\/g, '/').replace(/^\//, '')
        let bestMatch: string | null = null
        let bestLen = -1
        for (const p of filePaths) {
          const normP = p.replace(/\\/g, '/')
          if (normP === normTf || normP.endsWith('/' + normTf) || normP.endsWith('\\' + normTf)) {
            if (normP.length > bestLen) {
              bestMatch = p
              bestLen = normP.length
            }
          }
        }
        if (bestMatch) matchedPaths.push(bestMatch)
      }
      // 2. Reset chat & states
      isNewChatRef.current = true
      try {
        resetPreprocessCache()
        chatRef.current?.loadChat([])
        setFeatureTags(new Map<number, FileTag>([[1, 'PND']]))
        setActiveChatId(null)
        setChatHistoryKey((k) => k + 1)
        // 3. Reset prompt session and set file states
        await resetPromptSession(workspaceId)
        if (filePaths.size > 0) {
          await apiPost('/workspace/file-state/batch-remove', {
            WorkspaceId: workspaceId,
            RelativePaths: [...filePaths]
          })
        }
        const nextFileStates = new Map<string, FileTag>()
        for (const p of matchedPaths) {
          nextFileStates.set(p, 'PND')
        }
        setFileStates(nextFileStates)
        if (matchedPaths.length > 0) {
          await apiPost('/workspace/file-state/batch-set', {
            WorkspaceId: workspaceId,
            States: matchedPaths.map((p) => ({ RelativePath: p, Tag: 0 }))
          })
        }
        // 4. Run task (backend resolves files, dir structure, HELL.md)
        await chatRef.current?.runTask(description, detail.taskId)
      } catch (err) {
        console.error('Failed to run task:', err)
      } finally {
        isNewChatRef.current = false
      }
    }
    window.addEventListener('task-run', handleTaskRun)
    return () => {
      window.removeEventListener('task-run', handleTaskRun)
    }
  }, [workspaceId, filePaths])

  const [lineCount, setLineCount] = useState<number | null>(null)
  const [tokenCount, setTokenCount] = useState<number | null>(null)

  useEffect(() => {
    if (!workspaceId) return
    const selectedAbsolute = [...fileStates.keys()].filter((p) => filePaths.has(p))
    let cancelled = false
    const timer = setTimeout(async () => {
      if (cancelled) return
      if (selectedAbsolute.length === 0) {
        setLineCount(0)
        setTokenCount(0)
        return
      }
      try {
        const result = await apiPost<{ lines: number; tokens: number }>('/fs/count-lines', {
          WorkspaceId: workspaceId,
          RelativePaths: selectedAbsolute
        })
        if (!cancelled) {
          setLineCount(result.lines)
          setTokenCount(result.tokens)
        }
      } catch (e) {
        console.error('Failed to count lines:', e)
      }
    }, 300)
    return () => {
      cancelled = true
      clearTimeout(timer)
    }
  }, [workspaceId, fileStates, filePaths])

  return (
    <WorkspaceContext.Provider value={{ workspace, workspaceId, setWorkspaceId }}>
      <FileIncludeProvider>
        <div className="flex flex-col w-full h-full">
          <div className="flex flex-1 overflow-hidden" ref={layoutRef}>
            <div
              className="min-w-[160px] max-w-[520px] border-r border-border bg-background-soft flex flex-col"
              style={{
                width: `${leftWidth}px`,
                flexBasis: `${leftWidth}px`,
                flexGrow: 0,
                flexShrink: 0
              }}
            >
              <FileExplorer
ref={fileExplorerRef}
workspace={workspace}
refreshTrigger={fileRefreshKey}
onWorkspaceChange={handleWorkspaceChange}
                fileStates={fileStates}
                expandedDirs={expandedDirs}
                onToggleFile={handleToggleFile}
                onToggleExpand={handleToggleExpand}
                onClearSelections={handleClearSelections}
                onFilePathsChange={handleFilePathsChange}
                onDirPathsChange={handleDirPathsChange}
                dirStructureTag={dirStructureTag}
                onDirStructureTagChange={handleDirStructureTagChange}
              />
            </div>
            <div
              className="w-[3px] cursor-col-resize bg-transparent relative flex-shrink-0 z-10 transition-[background] duration-normal hover:bg-accent active:bg-accent before:absolute before:top-0 before:bottom-0 before:-left-[3px] before:-right-[3px]"
              onMouseDown={startResizeLeft}
            />
            <div className="flex-1 bg-background flex overflow-hidden min-w-0">
              <AIChat
                ref={chatRef}
                onNewChat={handleNewChat}
                onMessagesChange={handleMessagesChange}
                onUserSend={handleUserSend}
                onContextResolved={handleContextResolved}
              />
            </div>
            <div
              className="w-[3px] cursor-col-resize bg-transparent relative flex-shrink-0 z-10 transition-[background] duration-normal hover:bg-accent active:bg-accent before:absolute before:top-0 before:bottom-0 before:-left-[3px] before:-right-[3px]"
              onMouseDown={startResizeRight}
            />
            <div
              className="min-w-[160px] max-w-[520px] border-l border-border bg-background-soft flex flex-col"
              style={{
                width: `${rightWidth}px`,
                flexBasis: `${rightWidth}px`,
                flexGrow: 0,
                flexShrink: 0
              }}
            >
              <ChatHistory
                ref={chatHistoryRef}
                workspaceId={workspaceId}
                activeChatId={activeChatId}
                onSelectChat={handleSelectChat}
                onNewChat={handleNewChat}
                refreshKey={chatHistoryKey}
              />
            </div>
          </div>
          <StatusBar
            lineCount={workspace ? (lineCount ?? 0) : null}
            tokenCount={workspace ? (tokenCount ?? 0) : null}
            onCopy={handleCopy}
            onPaste={handlePaste}
            onSettings={() => setShowSettings(true)}
          />
        </div>
        {showSettings && <Settings onClose={() => setShowSettings(false)} />}
        <Whip active={whipActive} onToggle={handleToggleWhip} />
      </FileIncludeProvider>
    </WorkspaceContext.Provider>
  )
}

export default App