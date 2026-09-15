import React, { useCallback, useEffect, useRef, useState } from 'react'
import FileExplorer, { type FileExplorerHandle, type FileTag } from './components/FileExplorer'
import AIChat, { type AIChatHandle, type ChatMessage, conversationToMessages } from './components/AIChat'
import StatusBar from './components/StatusBar'
import Settings from './components/Settings'
import { WorkspaceContext } from './WorkspaceContext'
import { useLoading } from './LoadingContext'
import { useResizableLayout } from './hooks/useResizableLayout'
import { invalidateWorkspaceFileCache } from './utils/fileApply'
import { fetchChatModes, acknowledgePaste, resetPromptSession, type ChatModeInfo, type ConversationVariant } from './utils/PromptEngine'

import { useGlobalShortcuts } from './hooks/useGlobalShortcuts'
import { useSettings } from './SettingsContext'
import ChatHistory, { type ChatHistoryHandle } from './components/ChatHistory'
import { FileIncludeProvider } from './components/markdown/ApplyAll'
import Whip from './components/Whip'
import { apiPost, apiGet } from './utils/apiClient'
import { useRealtimeNotifications } from './hooks/useRealtimeNotifications'
import { useGraphStatus } from './hooks/useGraphStatus'

type FileStates = Map<string, FileTag>

function App(): React.JSX.Element {
  const { leftWidth, rightWidth, layoutRef, startResizeLeft, startResizeRight } =
    useResizableLayout()
  const { withLoading } = useLoading()
  const { reloadSettings } = useSettings()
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
  const needsRefreshAfterSwitchRef = useRef(false)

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
      const modeMap = ['Automatic', 'Planning', 'Coding', 'SubAgent', 'Testing', 'Initialize', 'Docs']
      const wsModeLabel = modeMap[wsInfo.mode] || 'Coding'
      chatRef.current?.setMode(wsModeLabel)
      setWorkspaceFeatures(newFeatures)
      const fsMap = new Map<string, FileTag>()
      for (const { relativePath, tag } of state.fileStates) {
        const normalizedTag: FileTag = tag === 2 ? 'ADD' : tag === 1 ? 'INQ' : 'PND'
        fsMap.set(relativePath, normalizedTag)
      }
      const ftMap = new Map<number, FileTag>()
      for (const { feature, tag } of state.featureStates ?? []) {
        const normalizedTag: FileTag = tag === 2 ? 'ADD' : tag === 1 ? 'INQ' : 'PND'
        ftMap.set(feature, normalizedTag)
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
              setFeatureTags(new Map<number, FileTag>([[1, 'PND'], [2, 'PND'], [4, 'PND']]))
setWorkspaceFeatures(7)
apiPost('/workspace/update-features', { WorkspaceId: touchResult.id, Features: 7 }).catch(() => {})
            }
          } else {
            setWorkspaceId(null)
            setFileStates(new Map())
            setExpandedDirs(new Set())
            setFeatureTags(new Map<number, FileTag>([[1, 'PND'], [2, 'PND'], [4, 'PND']]))
setWorkspaceFeatures(7)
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
      if (window.electronAPI?.getInitialWorkspace) {
        try {
          const initial = await window.electronAPI.getInitialWorkspace()
          if (!cancelled && initial) {
            await handleWorkspaceChange(initial)
            return
          }
        } catch (e) {
          console.warn('Failed to get initial workspace', e)
        }
      }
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

  useEffect(() => {
    if (!window.electronAPI?.onOpenWorkspacePath) return
    window.electronAPI.onOpenWorkspacePath((dir) => {
      handleWorkspaceChange(dir).catch((e) => console.error('Failed to open workspace:', e))
    })
  }, [handleWorkspaceChange])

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
        } else if (workspaceId) {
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
    } catch (e) {
      console.error('Failed to clear selections:', e)
    }
  }, [workspaceId])

  const handleFilePathsChange = useCallback((paths: Set<string>): void => {
    setFilePaths(paths)
  }, [])

  const handleBulkSetFiles = useCallback(
    async (paths: string[]): Promise<void> => {
      if (!workspaceId || paths.length === 0) return
      setFileStates((prev) => {
        const next = new Map(prev)
        for (const p of paths) {
          if (!next.has(p)) next.set(p, 'PND')
        }
        return next
      })
      const ctxId = activeChatIdRef.current
      try {
        if (ctxId) {
          await apiPost(`/chat/context/${ctxId}/file-state/batch-set`, {
            ContextId: parseInt(ctxId, 10),
            States: paths.map((p) => ({ RelativePath: p, Tag: 0 }))
          })
        } else {
          await apiPost('/workspace/file-state/batch-set', {
            WorkspaceId: workspaceId,
            States: paths.map((p) => ({ RelativePath: p, Tag: 0 }))
          })
        }
      } catch (e) {
        console.error('Failed to bulk set file states:', e)
      }
    },
    [workspaceId]
  )

  const handleClearSelectionsAwaitable = useCallback(async (): Promise<void> => {
    if (!workspaceId) return
    const toRemove: string[] = []
    fileStatesRef.current.forEach((state, path) => {
      if (state !== 'ADD') toRemove.push(path)
    })
    setFileStates((prev) => {
      const next = new Map<string, FileTag>()
      prev.forEach((state, path) => {
        if (state === 'ADD') next.set(path, 'ADD')
      })
      return next
    })
    if (toRemove.length === 0) return
    const ctxId = activeChatIdRef.current
    try {
      if (ctxId) {
        await apiPost(`/chat/context/${ctxId}/file-state/batch-remove`, {
          ContextId: parseInt(ctxId, 10),
          RelativePaths: toRemove
        })
      } else {
        await apiPost('/workspace/file-state/batch-remove', {
          WorkspaceId: workspaceId,
          RelativePaths: toRemove
        })
      }
    } catch (e) {
      console.error('Failed to batch remove file states:', e)
    }
  }, [workspaceId])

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
  const fileStateUpdateRef = useRef<(() => Promise<void>) | undefined>(undefined)

  useEffect(() => {
    latestCopyFnRef.current = async (): Promise<void> => {
      const prevFiles = new Map(fileStatesRef.current)
      const prevFeatures = new Map(featureTagsRef.current)
      try {
        if (!workspaceId) return
        const pndPaths: string[] = []
        fileStatesRef.current.forEach((t, p) => { if (t === 'PND') pndPaths.push(p) })
        const pndFeatures: number[] = []
        featureTagsRef.current.forEach((t, f) => { if (t === 'PND') pndFeatures.push(f) })
        if (pndPaths.length > 0) {
          setFileStates((prev) => {
            const next = new Map(prev)
            for (const p of pndPaths) if (next.get(p) === 'PND') next.set(p, 'INQ')
            return next
          })
        }
        if (pndFeatures.length > 0) {
          setFeatureTags((prev) => {
            const next = new Map(prev)
            for (const f of pndFeatures) if (next.get(f) === 'PND') next.set(f, 'INQ')
            return next
          })
        }
        const success = await chatRef.current?.copyByIndex()
        if (!success) {
          setFileStates(prevFiles)
          setFeatureTags(prevFeatures)
          return
        }
        await fileStateUpdateRef.current?.()
      } catch (e) {
        console.error('Failed to copy context:', e)
        setFileStates(prevFiles)
        setFeatureTags(prevFeatures)
      }
    }
  }, [workspaceId])

  const handleCopy = useCallback(() => {
    latestCopyFnRef.current?.()
  }, [])

  const handleUserSend = useCallback(() => {
  }, [])

  const handleNewChat = useCallback(async (): Promise<void> => {
    isNewChatRef.current = true
    fileStateFetchGeneration.current++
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
      const currentMode = chatRef.current?.getMode()
      if (currentMode && workspaceId && chatModes.some((m) => m.id === currentMode.toLowerCase())) {
        const modeToInt: Record<string, number> = { Automatic: 0, Planning: 1, Coding: 2, SubAgent: 3, Testing: 4, Initialize: 5, Docs: 6 }
        const modeInt = modeToInt[currentMode]
        if (modeInt !== undefined) {
          await apiPost('/workspace/update-mode', { WorkspaceId: workspaceId, Mode: modeInt })
        }
      }
      chatRef.current?.loadChat([])
      setActiveChatId(null)
      activeChatIdRef.current = null
      persistedMsgCountRef.current = 0
      if (workspaceId) {
        await loadWorkspaceState(workspaceId)
      }
      setChatHistoryKey((k) => k + 1)
    } catch (e) {
      console.error('Failed to create new chat:', e)
    } finally {
      isNewChatRef.current = false
      if (needsRefreshAfterSwitchRef.current) {
        needsRefreshAfterSwitchRef.current = false
        fileStateUpdateRef.current?.().catch(() => {})
      }
    }
  }, [workspaceId, loadWorkspaceState, chatModes])

  const handleSelectChat = useCallback(
    async (id: string): Promise<void> => {
      await withLoading(async () => {
        isSwitchingChatRef.current = true
        fileStateFetchGeneration.current++
        try {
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
            conversation: ConversationVariant[]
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
                let aggFeatures = 0
                for (const { feature, tag } of featureStatesResult) {
                  const normalizedTag: FileTag = tag === 2 ? 'ADD' : tag === 1 ? 'INQ' : 'PND'
                  ftMap.set(feature, normalizedTag)
                  aggFeatures |= feature
                }
                setFeatureTags(ftMap)
                setWorkspaceFeatures(aggFeatures)

            const messages: ChatMessage[] = await conversationToMessages(context.conversation)

            await new Promise<void>((resolve) => setTimeout(resolve, 0))
            const modeMap = ['Automatic', 'Planning', 'Coding', 'SubAgent', 'Testing', 'Initialize', 'Docs']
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
          if (needsRefreshAfterSwitchRef.current) {
            needsRefreshAfterSwitchRef.current = false
            fileStateUpdateRef.current?.().catch(() => {})
          }
        }
      })
    },
    [workspaceId, loadWorkspaceState, withLoading]
  )

  useEffect(() => {
    latestPasteFnRef.current = async (): Promise<void> => {
      const prevFiles = new Map(fileStatesRef.current)
      const prevFeatures = new Map(featureTagsRef.current)
      let ok = false
      try {
        if (workspaceId) {
          invalidateWorkspaceFileCache(workspaceId)
        }
        setFileStates((prev) => {
          const next = new Map(prev)
          next.forEach((t, p) => { if (t === 'INQ') next.set(p, 'ADD') })
          return next
        })
        setFeatureTags((prev) => {
          const next = new Map(prev)
          next.forEach((t, f) => { if (t === 'INQ') next.set(f, 'ADD') })
          return next
        })
        const pasted = await chatRef.current?.pasteAsAssistant()
        if (workspaceId) {
          await acknowledgePaste(workspaceId)
        }
        ok = pasted !== false
      } catch (e) {
        console.error('Failed to paste:', e)
      }
      if (!ok) {
        setFileStates(prevFiles)
        setFeatureTags(prevFeatures)
        return
      }
      await fileStateUpdateRef.current?.().catch(() => {})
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
        ? (workspaceFeaturesRef.current | feature)
        : (workspaceFeaturesRef.current & ~feature)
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
  }, [workspaceId])



  const handleToggleWhip = useCallback(() => {
    setWhipActive((prev) => !prev)
  }, [])

  const handleFileTreeRefresh = useCallback(() => {
    setFileRefreshKey((k) => k + 1)
  }, [])

  const fileStateFetchGeneration = useRef(0)
  const handleFileStateUpdate = useCallback(async () => {
    if (!workspaceId) return
    if (isSwitchingChatRef.current || isNewChatRef.current) {
      needsRefreshAfterSwitchRef.current = true
      return
    }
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
            let aggFeatures = 0
            for (const { feature, tag } of featureStatesResult) {
              const normalizedTag: FileTag = tag === 2 ? 'ADD' : tag === 1 ? 'INQ' : 'PND'
              ftMap.set(feature, normalizedTag)
              aggFeatures |= feature
            }
            setFeatureTags(ftMap)
            setWorkspaceFeatures(aggFeatures)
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

  useEffect(() => {
    fileStateUpdateRef.current = handleFileStateUpdate
  }, [handleFileStateUpdate])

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
  }, [])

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

  const [graphEventTick, setGraphEventTick] = useState(0)
  const [graphBuilding, setGraphBuilding] = useState(false)
  const graphStatus = useGraphStatus(workspaceId, graphEventTick)
  const graphState = graphBuilding && graphStatus !== 'embedding' ? 'building' : graphStatus

  const handleGraphUpdate = useCallback((data?: unknown) => {
    const msg = data as { type?: string; data?: { kind?: string } } | undefined
    if (msg?.type === 'graph_build_started') {
      const kind = msg.data?.kind
      if (kind === 'embeddings' || kind === 'load') {
        setGraphEventTick((t) => t + 1)
      } else {
        setGraphBuilding(true)
      }
    } else if (msg?.type === 'graph_build_failed') {
      setGraphBuilding(false)
      setGraphEventTick((t) => t + 1)
      console.warn('Code graph build failed', data)
    } else {
      setGraphBuilding(false)
      setGraphEventTick((t) => t + 1)
    }
  }, [])

  useRealtimeNotifications(workspaceId, workspace, {
    onFileTreeRefresh: handleFileTreeRefresh,
    onFileStateUpdate: handleFileStateUpdate,
    onExpandedDirUpdate: handleExpandedDirUpdate,
    onChatHistoryRefresh: handleChatHistoryRefresh,
    onChatContentRefresh: handleFileStateUpdate,
    onPromptEngineEvent: handlePromptEngineEvent,
    onSettingsReload: reloadSettings,
    onFullReset: handleFullReset,
    onGraphUpdate: handleGraphUpdate,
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
    const handleRunBlockEvent = async (
      e: Event,
      fallbackMode: 'SubAgent'
    ): Promise<void> => {
      const detail = (e as CustomEvent).detail as {
        files: string[]
        description: string
        taskId: string
        subContextId?: number | null
        mode?: 'SubAgent'
      }
      if (!detail || !workspaceId) return
      const { files: taskFiles, description, subContextId } = detail
      const runMode = detail.mode ?? fallbackMode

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

      // 2. Reset chat and move to the new sub-context
      isNewChatRef.current = true
      try {
        const targetContextId = subContextId ?? null
        if (targetContextId != null) {
          chatRef.current?.loadChat([], runMode, String(targetContextId), detail.taskId)
          setActiveChatId(String(targetContextId))
          activeChatIdRef.current = String(targetContextId)
        } else {
          chatRef.current?.loadChat([])
          setActiveChatId(null)
          activeChatIdRef.current = null
        }
        const copiedFeatures = [...featureTagsRef.current.keys()]
        const nextFeatureTags = new Map<number, FileTag>(
          copiedFeatures.map((f) => [f, 'PND'] as [number, FileTag])
        )
        setFeatureTags(nextFeatureTags)
        setChatHistoryKey((k) => k + 1)

        // 3. Reset prompt session and clear prior workspace file states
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

        // 4. Run the sub-agent in the new sub-context and attach the matched files + copied features
        await chatRef.current?.runTask(
          description,
          detail.taskId,
          targetContextId ?? undefined,
          matchedPaths,
          runMode,
          copiedFeatures
        )
      } catch (err) {
        console.error(`Failed to run ${runMode.toLowerCase()} block:`, err)
      } finally {
        isNewChatRef.current = false
        if (needsRefreshAfterSwitchRef.current) {
          needsRefreshAfterSwitchRef.current = false
          fileStateUpdateRef.current?.().catch(() => {})
        }
      }
    }

    const handleSubAgentRun = (e: Event): void => {
      handleRunBlockEvent(e, 'SubAgent').catch(() => {})
    }

    window.addEventListener('sub-agent-run', handleSubAgentRun)
    return () => {
      window.removeEventListener('sub-agent-run', handleSubAgentRun)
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
        const result = await apiPost<{ lines: number; tokens: number }>('/workspace/fs/count-lines', {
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
                featureTags={featureTags}
                onFeatureToggle={handleFeatureToggle}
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
                graphAvailable={graphState === 'ready'}
                onClearSelections={handleClearSelectionsAwaitable}
                onSelectFiles={handleBulkSetFiles}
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
            graphState={graphState}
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