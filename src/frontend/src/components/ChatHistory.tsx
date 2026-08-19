import React, {
  forwardRef,
  memo,
  useCallback,
  useEffect,
  useImperativeHandle,
  useMemo,
  useRef,
  useState
} from 'react'
import { ChevronDown, Clock, Plus, Search, Trash2, X } from 'lucide-react'
import '../styles/ChatHistory.css'
import { apiDelete, apiGet } from '../utils/apiClient'
import { useLoading } from '../LoadingContext'

export interface ChatSession {
  id: number
  workspaceId: number
  title: string
  createdAt: number
  updatedAt: number
  mode?: number | null
  subContextId?: string | null
  subContextType?: number | null
  parentContextId?: number | null
  messagesPreview: string | null
  features: number
}

interface ChatHistoryProps {
  workspaceId: number | null
  activeChatId: string | null
  onSelectChat: (id: string) => void
  onNewChat: () => void
  refreshKey: number
}

const MODE_LABELS = ['Automatic', 'Planning', 'Coding', 'Review', 'Testing', 'Initialize', 'Docs']

const GROUP_ORDER = ['Today', 'Yesterday', 'Previous 7 Days', 'Previous 30 Days', 'Older']

function startOfDay(year: number, month: number, date: number): Date {
  return new Date(year, month, date)
}

const SHORT_MONTHS = [
  'Jan',
  'Feb',
  'Mar',
  'Apr',
  'May',
  'Jun',
  'Jul',
  'Aug',
  'Sep',
  'Oct',
  'Nov',
  'Dec'
]

function formatItemTime(ts: number, todayStart: number, yesterdayStart: number): string {
  if (ts >= todayStart) {
    const offset = ts - todayStart
    const h = Math.floor(offset / 3600000)
    const m = Math.floor((offset % 3600000) / 60000)
    return `${h < 10 ? '0' : ''}${h}:${m < 10 ? '0' : ''}${m}`
  }
  if (ts >= yesterdayStart) {
    return 'Yesterday'
  }
  const d = new Date(ts)
  return `${SHORT_MONTHS[d.getMonth()]} ${d.getDate()}`
}

function groupByTime(sessions: ChatSession[]): Map<string, ChatSession[]> {
  const now = new Date()
  const todayStart = startOfDay(now.getFullYear(), now.getMonth(), now.getDate())
  const yesterdayStart = startOfDay(now.getFullYear(), now.getMonth(), now.getDate() - 1)
  const weekAgo = startOfDay(now.getFullYear(), now.getMonth(), now.getDate() - 6)
  const monthAgo = startOfDay(now.getFullYear(), now.getMonth(), now.getDate() - 29)

  const groups = new Map<string, ChatSession[]>()
  for (const s of sessions) {
    const d = new Date(s.updatedAt)
    let key: string
    if (d >= todayStart) key = 'Today'
    else if (d >= yesterdayStart) key = 'Yesterday'
    else if (d >= weekAgo) key = 'Previous 7 Days'
    else if (d >= monthAgo) key = 'Previous 30 Days'
    else key = 'Older'
    if (!groups.has(key)) groups.set(key, [])
    groups.get(key)!.push(s)
  }
  for (const [, items] of groups) {
    items.sort((a, b) => b.updatedAt - a.updatedAt)
  }
  return groups
}

interface ChatHistoryItemProps {
  session: ChatSession
  isActive: boolean
  formattedTime: string
  onSelect: (id: string) => void
  onDelete: (e: React.MouseEvent, id: string) => void
}

const ChatHistoryItem = memo(function ChatHistoryItem({
  session,
  isActive,
  formattedTime,
  onSelect,
  onDelete
}: ChatHistoryItemProps): React.JSX.Element {
  const handleClick = useCallback(() => onSelect(String(session.id)), [onSelect, session.id])
  const handleDeleteClick = useCallback(
    (e: React.MouseEvent) => onDelete(e, String(session.id)),
    [onDelete, session.id]
  )

  return (
    <div className={`chat-history-item ${isActive ? 'active' : ''}`} onClick={handleClick}>
      <div className="chat-history-item-content">
        <span className="chat-history-item-title">{session.title || 'New Chat'}</span>
        <span className="chat-history-item-meta">
                  {session.mode != null && (
          <span
            className={`chat-history-item-mode chat-history-item-mode--${(MODE_LABELS[session.mode] || 'Coding').toLowerCase()}`}
          >
            {MODE_LABELS[session.mode] || 'Coding'}
          </span>
        )}
          {session.subContextId != null && session.subContextId !== '' && session.subContextType === 1 && (
            <span className="chat-history-item-mode chat-history-item-mode--task">
              TASK {session.subContextId}
            </span>
          )}
          {session.subContextId != null && session.subContextId !== '' && session.subContextType === 2 && (
            <span className="chat-history-item-mode chat-history-item-mode--review">
              REVIEW {session.subContextId}
            </span>
          )}
          <span className="chat-history-item-date">{formattedTime}</span>
        </span>
      </div>
      <button className="chat-history-delete" onClick={handleDeleteClick} title="Delete">
        <Trash2 size={12} />
      </button>
    </div>
  )
})

export interface ChatHistoryHandle {
  navigateUp: () => void
  navigateDown: () => void
}

const ChatHistory = forwardRef<ChatHistoryHandle, ChatHistoryProps>(function ChatHistory(
  { workspaceId, activeChatId, onSelectChat, onNewChat, refreshKey },
  ref
): React.JSX.Element {
  const [sessions, setSessions] = useState<ChatSession[]>([])
  const [search, setSearch] = useState('')
  const [collapsedGroups, setCollapsedGroups] = useState<Set<string>>(new Set())
  const [loading, setLoading] = useState(true)
  const { withLoading } = useLoading()

  const prevWorkspaceIdRef = useRef<number | null>(null)

  useEffect(() => {
    if (!workspaceId) {
      setSessions([])
      setLoading(false)
      prevWorkspaceIdRef.current = null
      return
    }
    const isWorkspaceChange = prevWorkspaceIdRef.current !== workspaceId
    prevWorkspaceIdRef.current = workspaceId
    if (isWorkspaceChange) {
      setLoading(true)
    }
    let ignore = false
    apiGet<ChatSession[]>(`/chat/contexts?workspaceId=${workspaceId}`)
      .then((result) => {
        if (!ignore) {
          setSessions(result || [])
          setLoading(false)
        }
      })
      .catch((e) => {
        console.error('Failed to get chat sessions:', e)
        if (!ignore) setLoading(false)
      })
    return () => {
      ignore = true
    }
  }, [workspaceId, refreshKey])

  const activeChatIdRef = useRef(activeChatId)
  activeChatIdRef.current = activeChatId

  const handleDelete = useCallback(
    async (e: React.MouseEvent, id: string) => {
      e.stopPropagation()
      try {
        await withLoading(async () => {
          await apiDelete(`/chat/context/${id}`)
          const result = await apiGet<ChatSession[]>(
            `/chat/contexts?workspaceId=${workspaceId}`
          )
          setSessions(result || [])
          if (activeChatIdRef.current === id) {
            onNewChat()
          }
        })
      } catch (err) {
        console.error('Failed to delete chat session:', err)
      }
    },
    [onNewChat, workspaceId, withLoading]
  )

  const [searchResults, setSearchResults] = useState<ChatSession[] | null>(null)
  const searchDebounceRef = useRef<ReturnType<typeof setTimeout> | undefined>(undefined)
  const searchAbortRef = useRef<AbortController | null>(null)
  const searchRef = useRef(search)
  searchRef.current = search

  useEffect(() => {
    if (!search.trim() || !workspaceId) {
      setSearchResults(null)
      clearTimeout(searchDebounceRef.current)
      searchAbortRef.current?.abort()
      searchAbortRef.current = null
      return
    }
    const q = search.trim()
    clearTimeout(searchDebounceRef.current)
    searchAbortRef.current?.abort()
    searchAbortRef.current = null
    searchDebounceRef.current = setTimeout(async () => {
      const controller = new AbortController()
      searchAbortRef.current = controller
      try {
        const results = await apiGet<ChatSession[]>(
          `/chat/contexts/search?workspaceId=${workspaceId}&query=${encodeURIComponent(q)}`,
          controller.signal
        )
        if (q === searchRef.current.trim()) {
          setSearchResults(results || [])
        }
      } catch (e) {
        if (e instanceof DOMException && e.name === 'AbortError') return
        console.error('Failed to search chat sessions:', e)
        if (q === searchRef.current.trim()) {
          setSearchResults([])
        }
      }
    }, 200)
    return () => {
      clearTimeout(searchDebounceRef.current)
      searchAbortRef.current?.abort()
      searchAbortRef.current = null
    }
  }, [search, workspaceId])

  const filtered = searchResults ?? sessions
  const grouped = useMemo(() => groupByTime(filtered), [filtered])

  const toggleGroup = useCallback((key: string) => {
    setCollapsedGroups((prev) => {
      const next = new Set(prev)
      if (next.has(key)) next.delete(key)
      else next.add(key)
      return next
    })
  }, [])

  const formattedTimes = useMemo(() => {
    const now = new Date()
    const todayStart = startOfDay(now.getFullYear(), now.getMonth(), now.getDate()).getTime()
    const yesterdayStart = startOfDay(
      now.getFullYear(),
      now.getMonth(),
      now.getDate() - 1
    ).getTime()
    const map = new Map<string, string>()
    for (const s of filtered) {
      map.set(String(s.id), formatItemTime(s.updatedAt, todayStart, yesterdayStart))
    }
    return map
  }, [filtered])

  const visibleIds = useMemo(() => {
    const ids: string[] = []
    for (const groupKey of GROUP_ORDER) {
      if (collapsedGroups.has(groupKey)) continue
      const items = grouped.get(groupKey)
      if (!items) continue
      for (const s of items) ids.push(String(s.id))
    }
    return ids
  }, [grouped, collapsedGroups])

  const navigate = useCallback(
    (direction: 'up' | 'down') => {
      if (visibleIds.length === 0) return
      const currentIdx = activeChatId ? visibleIds.indexOf(activeChatId) : -1
      let nextIdx: number
      if (currentIdx === -1) {
        nextIdx = direction === 'up' ? visibleIds.length - 1 : 0
      } else {
        nextIdx =
          direction === 'up'
            ? Math.max(0, currentIdx - 1)
            : Math.min(visibleIds.length - 1, currentIdx + 1)
      }
      const nextId = visibleIds[nextIdx]
      if (nextId && nextId !== activeChatId) {
        onSelectChat(nextId)
      }
    },
    [visibleIds, activeChatId, onSelectChat]
  )

  useImperativeHandle(
    ref,
    () => ({
      navigateUp: () => navigate('up'),
      navigateDown: () => navigate('down')
    }),
    [navigate]
  )

  return (
    <div className="chat-history">
      <div className="chat-history-header">
        <div className="chat-history-header-left">
          <span className="chat-history-title">History</span>
          <span className="chat-history-count">
            {search ? `${filtered.length}/${sessions.length}` : sessions.length}
          </span>
        </div>
        <button className="chat-history-header-btn" onClick={onNewChat} title="New Chat">
          <Plus size={14} className="chat-history-header-btn-icon" />
        </button>
      </div>
      <div className="chat-history-search">
        <Search size={13} className="chat-history-search-icon" />
        <input
          type="text"
          placeholder="Search chats..."
          value={search}
          onChange={(e) => setSearch(e.target.value)}
          className="chat-history-search-input"
        />
        {search && (
          <button className="chat-history-search-clear" onClick={() => setSearch('')} title="Clear">
            <X size={12} />
          </button>
        )}
      </div>
      <div className="chat-history-list">
        {loading ? (
          <div className="chat-history-skeleton">
            {Array.from({ length: 6 }).map((_, i) => (
              <div key={i} className="chat-history-skeleton-item">
                <div className="chat-history-skeleton-icon" />
                <div className="chat-history-skeleton-content">
                  <div
                    className="chat-history-skeleton-bar"
                    style={{ width: `${45 + ((i * 17) % 45)}%` }}
                  />
                  <div
                    className="chat-history-skeleton-bar chat-history-skeleton-bar--sm"
                    style={{ width: `${25 + ((i * 11) % 30)}%` }}
                  />
                </div>
              </div>
            ))}
          </div>
        ) : filtered.length === 0 ? (
          <div className="chat-history-empty">
            {search ? (
              <Search size={24} strokeWidth={1.5} className="chat-history-empty-icon" />
            ) : (
              <Clock size={24} strokeWidth={1.5} className="chat-history-empty-icon" />
            )}
            <p className="chat-history-empty-text">
              {search ? 'No matching chats' : 'No chat history'}
            </p>
          </div>
        ) : (
          GROUP_ORDER.map((groupKey) => {
            const items = grouped.get(groupKey)
            if (!items || items.length === 0) return null
            const collapsed = collapsedGroups.has(groupKey)
            return (
              <div key={groupKey} className="chat-history-group">
                <div className="chat-history-group-header" onClick={() => toggleGroup(groupKey)}>
                  <ChevronDown
                    size={12}
                    className={`chat-history-group-chevron ${collapsed ? 'collapsed' : ''}`}
                  />
                  <span className="chat-history-group-title">{groupKey}</span>
                  <span className="chat-history-group-count">{items.length}</span>
                </div>
                {!collapsed && (
                  <div className="chat-history-group-items">
                    {items.map((session) => (
                      <ChatHistoryItem
                        key={session.id}
                        session={session}
                        isActive={activeChatId === String(session.id)}
                        formattedTime={formattedTimes.get(String(session.id)) ?? ''}
                        onSelect={onSelectChat}
                        onDelete={handleDelete}
                      />
                    ))}
                  </div>
                )}
              </div>
            )
          })
        )}
      </div>
    </div>
  )
})

export default memo(ChatHistory)