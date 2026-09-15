import React, {forwardRef, memo, useCallback, useEffect, useImperativeHandle, useMemo, useRef, useState} from 'react'
import {Bot, Check, ChevronDown, ChevronLeft, ChevronRight, Copy, Pencil, Play, Plus, X} from 'lucide-react'
import fireAnimation from '../assets/img/fire-animation.gif'
import {useVirtualizer} from '@tanstack/react-virtual'
import Markdown, {type ContentBlock} from './Markdown'
import ContextMenu from './ContextMenu'
import '../styles/AIChat.css'
import {useClickOutside} from '../hooks/useClickOutside'
import {useAutoResizeTextarea} from '../hooks/useAutoResizeTextarea'
import {
  addAIVariant,
  buildPrompt,
  editUserVariantText,
  fetchActiveConversation,
  type ChatModeInfo,
  type ConversationVariant,
  fetchChatModes,
  fetchVariantSiblings,
  sendMessage,
  setPromptMode,
  setVariantActive
} from '../utils/PromptEngine'
import {buildRawTextFromBlocks} from '../utils/markdownParser'
import {queryGraphFiles} from '../utils/graphAutoSelect'
import {useWorkspace} from '../WorkspaceContext'
import {useSettings} from '../SettingsContext'
import {useLoading} from '../LoadingContext'
import {clipboardReadText, clipboardWriteText} from '../utils/clipboard'
import {apiGet, apiPost, verifyContextBlocks} from '../utils/apiClient'

export interface MessageVariant {
    content: string
    timestamp: Date
    blocks?: ContentBlock[]
    variantId?: number
}

export interface ChatMessage {
    id: string
    role: 'user' | 'assistant'
    variants: MessageVariant[]
    activeVariant: number
}

let nextId = 0

function generateId(): string {
    return `msg-${Date.now()}-${nextId++}`
}

const NEAR_BOTTOM_THRESHOLD = 100

const RUNNABLE_BLOCK_TYPES = new Set([4, 10])

export async function conversationToMessages(conversation: ConversationVariant[]): Promise<ChatMessage[]> {
  const siblingLists = await Promise.all(
    conversation.map(async (node) => {
      try {
        return await fetchVariantSiblings(node.id, node.role)
      } catch {
        return [node]
      }
    })
  )

  return conversation.map((node, index) => {
    const siblings = siblingLists[index]
    const isUser = node.role === 0
    const variants: MessageVariant[] = siblings.map((sibling) => {
      if ('text' in sibling) {
        return {
          content: sibling.text,
          timestamp: new Date(sibling.createdAt),
          variantId: sibling.id
        }
      }

      const blocks: ContentBlock[] = (sibling.blocks ?? []).map((block) => ({
        id: block.id,
        blockType: block.blockType,
        orderIndex: block.orderIndex,
        data: block.data,
        searchText: block.searchText,
        isApplied: block.isApplied,
        isExecuted: block.isExecuted,
        verifyState: block.verifyState ?? 0,
        verifyMessage: block.verifyMessage ?? null
      }))

      return {
        content: buildRawTextFromBlocks(blocks),
        timestamp: new Date(sibling.createdAt),
        blocks,
        variantId: sibling.id
      }
    })

    const activeIdx = siblings.findIndex((sibling) => sibling.isActive)

    return {
      id: `${isUser ? 'u' : 'a'}-${node.id}`,
      role: isUser ? 'user' : 'assistant',
      variants,
      activeVariant: activeIdx >= 0 ? activeIdx : 0
    }
  })
}

type ChatMode = string

const WELCOME_LINES = [
    'what the HELL is going on?',
    'what the HELL is coding on?',
    'coding feels like HELL',
    'what the HELL?',
    'another day living in HELL',
    'go to HELL (and write some code)',
    'welcome to HELL — commits are forever',
    'HELL freezes over... eventually, when the tests pass',
    'HELL is where the bugs are',
    'merge conflict? straight to HELL',
    'it works on my machine — said no one in HELL',
    'HELL is a warm, cozy IDE',
    'in HELL, all errors are unhandled',
    'in HELL, the AI does the coding and you do the debugging',
    'HELL yeah!',
    'straight outta HELL',
    'HELL is open for business',
    'welcome to the inferno',
    'HELL hath no fury like a failing CI',
    'abandon hope, ye who enter HELL',
    'no rest for the wicked (or the devs in HELL)',
    'the 9th circle of HELL is legacy code',
    'in HELL, the linter watches you sleep',
    'HELL is just production with more honesty',
    'welcome to HELL — git push --force',
    'in HELL, PRs go to rot',
    'in HELL, git blame tells no lies',
    'in HELL, merge conflicts are a lifestyle',
    'welcome to HELL — the sprint never ends',
    'HELL is the only place where NaN === NaN is still false',
    'in HELL, the compiler is always right',
    'in HELL, semicolons go missing',
    'in HELL, TODO comments live forever',
    'every npm install in HELL is a fresh torment',
    'in HELL, indentation wars are eternal',
    'in HELL, stack traces go to die',
    'welcome to HELL — pair program with the devil',
    'HELL has 9 circles of debugging',
    'welcome to HELL — the coffee is stale and so are the deps',
    'welcome to HELL — the build is always red',
    'in HELL, every bug is a feature request',
    'in HELL, your backlog has a backlog',
    "in HELL, `console.log('here')` is a debugging strategy",
    'HELL is the only place where `git push --force` feels like therapy',
    'in HELL, every // TODO becomes a // NEVER',
    'in HELL, your tests pass locally but fail in CI — forever',
    'in HELL, `undefined is not a function` is the official greeting',
    'in HELL, all your dependencies are 3 major versions behind',
    'in HELL, `npm audit fix` just adds more vulnerabilities',
    'in HELL, the stack trace goes so deep it wraps around',
    "in HELL, `null` and `undefined` are not equal — they're roommates",
    'in HELL, `git blame` always points at you',
    'HELL has standups that never sit down',
    'in HELL, every sprint retro is a roast session',
    'in HELL, the PM adds scope during the deploy',
    'in HELL, your PR has been open since the last ice age',
    "in HELL, 'it's just a quick fix' is the most dangerous phrase",
    'in HELL, code review is a blood sport',
    'in HELL, the linter has more authority than the tech lead',
    'in HELL, the AI writes the code and you write the excuses',
    'in HELL, even the AI asks for more context',
    "in HELL, copilot is the pilot and you're the passenger",
    'in HELL, the AI generates code faster than you can reject it',
    'in HELL, hallucinations are a workplace hazard',
    'in HELL, production is just staging with more anxiety',
    'in HELL, every deploy is a leap of faith',
    "in HELL, dark mode isn't a theme — it's a warning",
    'in HELL, rebasing is a circle of its own',
    'in HELL, your .env file is publicly committed and everyone knows',
    'in HELL, the coffee is decaf and the wifi is throttled',
    'in HELL, the only constant is technical debt',
    'welcome to HELL — where the debugger fears to tread',
    'HELL runs on caffeine and bad decisions',
    'one does not simply exit HELL',
    'HELL now comes with 100% more edge cases',
    'your code has been sentenced to HELL',
    'welcome to HELL — please ignore the screaming compiler',
    "HELL exists because production wasn't painful enough",
    'git commit first, panic later',
    'in HELL, undefined behavior is a feature',
    'welcome to HELL — enjoy your infinite loading spinner',
    'in HELL, every fix creates two new bugs',
    'abandon stack overflow, all ye who enter here',
    'HELL is now compiling... eventually',
    'there is no escape from HELL, only hot reload',
    'in HELL, stack traces are bedtime stories',
    'welcome to HELL — hope you like merge conflicts',
    'the bugs were already here when we arrived',
    'in HELL, rubber ducks cry',
    'your technical debt has accrued interest',
    'in HELL, every branch is a feature branch',
    'welcome to HELL — the CI is judging you',
    "there's a special place in HELL for force pushes",
    'in HELL, hope returns a 404',
    'segmentation fault (of the soul)',
    'in HELL, "it works locally" isn\'t enough',
    'welcome to HELL — please sacrifice another dependency',
    'in HELL, npm installs measure geological time',
    'loading HELL... this may take forever',
    'in HELL, the garbage collector missed this one',
    'warning: entering HELL may cause spontaneous refactoring',
    'HELLo world',
    'HELL now features premium existential errors',
    'sudo enter HELL',
    'the only way out is through the debugger',
    'welcome to HELL — your PR has 173 comments',
    'HELL is home to the recursive bug report',
    'your semicolon has been found guilty',
    'in HELL, exceptions are the rule',
    'welcome to HELL — AI writes code, humans explain it',
    "CTRL+Z doesn't work here",
    'every path leads to HELL',
    'in HELL, TODO means "not today"',
    'you have reached the final boss: legacy code',
    'in HELL, there are 99 little bugs in the code',
    'the compiler hungers',
    'welcome to HELL — please resolve the conflicts within yourself',
    'commit messages are forever, shame is eternal',
    'in HELL, undefined is defined by vibes',
    'error 666: developer not found',
    'here we code again',
    'HELL-o there',
    'HELLvetica is the only font here',
    'what the shell? welcome to HELL',
    "HELL yeah, let's ship bugs",
    'go to HELL, but bring unit tests',
    'HELLo from the other IDE',
    'HELL hath no fury like a missing semicolon',
    "HELL is other people's code",
    'HELLo darkness, my old compiler',
    'HELL now comes with extra 🔥... figuratively',
    'the 10th circle of HELL is CSS',
    'HELL is where the Khamenei are',
    'Codex? Claude? No thanks, Im living in HELL',
    'Fuckoff, I haven’t been coding for years',
    'Another day to fuck Qwen',
    'Lets fuck Qwen tonight'
]

function ModeSelector({
                          mode,
                          modes,
                          onChange
                      }: {
    mode: ChatMode
    modes: ChatModeInfo[]
    onChange: (mode: ChatMode) => void
}): React.JSX.Element {
    const [isOpen, setIsOpen] = useState(false)
    const ref = useClickOutside<HTMLDivElement>(() => setIsOpen(false), isOpen)

    return (
        <div className={`ai-chat-input-mode ${isOpen ? 'open' : ''}`} ref={ref}>
            <span className="ai-chat-input-mode-label">Mode</span>
            <button
                type="button"
                className="ai-chat-input-mode-trigger"
                onClick={() => setIsOpen((v) => !v)}
                aria-haspopup="listbox"
                aria-expanded={isOpen}
            >
                <span>{mode}</span>
                <ChevronDown size={13} className="chevron"/>
            </button>
            {isOpen && (
                <div className="ai-chat-mode-menu" role="listbox">
                    {modes.map((m) => {
                        const label = m.label
                        return (
                            <button
                                key={label}
                                type="button"
                                className={`ai-chat-mode-option ${label === mode ? 'active' : ''}`}
                                role="option"
                                aria-selected={label === mode}
                                onClick={() => {
                                    onChange(label)
                                    setIsOpen(false)
                                }}
                            >
                                <span>{label}</span>
                                <Check size={13} className="mode-check"/>
                            </button>
                        )
                    })}
                </div>
            )}
        </div>
    )
}

function TypingIndicator(): React.JSX.Element {
    return (
        <div className="chat-message chat-message-ai">
            <div className="chat-message-body">
                <div className="chat-bubble chat-bubble-ai">
                    <div className="chat-typing">
                        <span className="chat-typing-dot"/>
                        <span className="chat-typing-dot"/>
                        <span className="chat-typing-dot"/>
                    </div>
                </div>
            </div>
        </div>
    )
}

function formatTime(date: Date): string {
    return date.toLocaleTimeString([], {hour: '2-digit', minute: '2-digit', hour12: false})
}

type TypingState = 'typing' | 'pausing' | 'glitching' | 'waiting' | 'deleting' | 'idle'

interface TypingResult {
    text: string
    glitch: string | null
    state: TypingState
}

const GLITCH_CHARS = '!@#$%^&*<>{}[]|/\\~`0123456789'

function useTypingAnimation(lines: string[], active: boolean): TypingResult {
    const [displayText, setDisplayText] = useState('')
    const [lineIndex, setLineIndex] = useState(() => Math.floor(Math.random() * lines.length))
    const [charIndex, setCharIndex] = useState(0)
    const [isDeleting, setIsDeleting] = useState(false)
    const [state, setState] = useState<TypingState>('idle')
    const [glitch, setGlitch] = useState<string | null>(null)
    const [prevActive, setPrevActive] = useState(active)

    // Reset state during rendering when active changes
    if (active !== prevActive) {
        setPrevActive(active)
        if (!active) {
            setState('idle')
            setGlitch(null)
        }
    }

    let derivedState: TypingState = state
    if (!active) {
        derivedState = 'idle'
    } else if (isDeleting) {
        derivedState = 'deleting'
    } else if (charIndex >= (lines[lineIndex]?.length ?? 0)) {
        derivedState = 'waiting'
    } else if (glitch !== null) {
        derivedState = 'glitching'
    }

    useEffect(() => {
        if (!active) {
            return
        }

        const currentLine = lines[lineIndex]
        let timeout: number
        let glitchTimeout: number | undefined

        if (!isDeleting) {
            if (charIndex >= currentLine.length) {
                const pauseDuration = 1400 + Math.random() * 1600
                timeout = window.setTimeout(() => {
                    setIsDeleting(true)
                }, pauseDuration)
            } else {
                const roll = Math.random()
                const nextChar = currentLine[charIndex]

                if (roll < 0.035) {
                    const wrongChar = GLITCH_CHARS[Math.floor(Math.random() * GLITCH_CHARS.length)]
                    Promise.resolve().then(() => setGlitch(wrongChar))
                    const glitchDuration = 80 + Math.random() * 80
                    glitchTimeout = window.setTimeout(() => {
                        setGlitch(null)
                        setDisplayText(currentLine.slice(0, charIndex + 1))
                        setCharIndex(charIndex + 1)
                    }, glitchDuration)
                } else if (roll < 0.09) {
                    Promise.resolve().then(() => setState('pausing'))
                    timeout = window.setTimeout(
                        () => {
                            setDisplayText(currentLine.slice(0, charIndex + 1))
                            setCharIndex(charIndex + 1)
                        },
                        180 + Math.random() * 520
                    )
                } else {
                    Promise.resolve().then(() => setState('typing'))
                    let delay = 35 + Math.random() * 55
                    if (nextChar === ' ') {
                        delay *= 0.5
                    } else if ('.,!?;:'.includes(nextChar)) {
                        delay += 100 + Math.random() * 150
                    } else if ('—-'.includes(nextChar)) {
                        delay += 50 + Math.random() * 80
                    }
                    timeout = window.setTimeout(() => {
                        setDisplayText(currentLine.slice(0, charIndex + 1))
                        setCharIndex(charIndex + 1)
                    }, delay)
                }
            }
        } else {
            if (charIndex > 0) {
                const roll = Math.random()
                let delay = 16 + Math.random() * 22
                if (roll < 0.2) delay *= 0.35
                timeout = window.setTimeout(() => {
                    setDisplayText(currentLine.slice(0, charIndex - 1))
                    setCharIndex(charIndex - 1)
                }, delay)
            } else {
                timeout = window.setTimeout(
                    () => {
                        let nextIndex = Math.floor(Math.random() * lines.length)
                        if (lines.length > 1 && nextIndex === lineIndex) {
                            nextIndex = (nextIndex + 1) % lines.length
                        }
                        setLineIndex(nextIndex)
                        setIsDeleting(false)
                    },
                    250 + Math.random() * 350
                )
            }
        }

        return () => {
            clearTimeout(timeout)
            if (glitchTimeout !== undefined) clearTimeout(glitchTimeout)
        }
    }, [active, charIndex, isDeleting, lineIndex, lines])

    return {text: displayText, glitch, state: derivedState}
}

interface EditMessageProps {
    initialContent: string
    messageId: string
    onEdit: (id: string, content: string) => void | Promise<void>
    onCancelEdit: () => void
}

function EditMessage({
                         initialContent,
                         messageId,
                         onEdit,
                         onCancelEdit
                     }: EditMessageProps): React.JSX.Element {
    const [editContent, setEditContent] = useState(initialContent)
    const editRef = useRef<HTMLTextAreaElement>(null)
    const resizeTextarea = useAutoResizeTextarea()

    useEffect(() => {
        if (editRef.current) {
            editRef.current.focus()
            resizeTextarea(editRef.current)
        }
    }, [resizeTextarea])

    const handleEditKeyDown = (e: React.KeyboardEvent<HTMLTextAreaElement>): void => {
        if (e.key === 'Enter' && !e.shiftKey) {
            e.preventDefault()
            onEdit(messageId, editContent)
        } else if (e.key === 'Escape') {
            onCancelEdit()
        }
    }

    const handleEditInput = (e: React.ChangeEvent<HTMLTextAreaElement>): void => {
        setEditContent(e.target.value)
        resizeTextarea(e.target)
    }

    return (
        <>
      <textarea
          ref={editRef}
          className="chat-edit-area"
          value={editContent}
          onChange={handleEditInput}
          onKeyDown={handleEditKeyDown}
          rows={1}
      />
            <div className="chat-edit-actions">
                <button className="btn-ghost" onClick={onCancelEdit}>
                    <X size={12}/> Cancel
                </button>
                <button className="btn-primary" onClick={() => onEdit(messageId, editContent)}>
                    <Check size={12}/> Save
                </button>
            </div>
        </>
    )
}

const MessageBubble = memo(function MessageBubble({
                                                      message,
                                                      isEditing,
                                                      isCopied,
                                                      onVariantChange,
                                                      onEdit,
                                                      onStartEdit,
                                                      onCancelEdit,
                                                      onCopy,
                                                      showContinue,
                                                      onContinue
                                                  }: {
    message: ChatMessage
    isEditing: boolean
    isCopied: boolean
    onVariantChange: (id: string, dir: 'prev' | 'next') => void
    onEdit: (id: string, content: string) => void | Promise<void>
    onStartEdit: (id: string) => void
    onCancelEdit: () => void
    onCopy: (id: string, content: string) => void
    showContinue?: boolean
    onContinue?: () => void
}): React.JSX.Element {
    const isUser = message.role === 'user'
    const variant = message.variants[message.activeVariant]
    const hasVariants = message.variants.length > 1

    return (
        <div className={`chat-message ${isUser ? 'chat-message-user' : 'chat-message-ai'}`}>
            <div className="chat-message-body">
                {isEditing ? (
                    <EditMessage
                        key={message.id + '-' + message.activeVariant}
                        initialContent={variant.content}
                        messageId={message.id}
                        onEdit={onEdit}
                        onCancelEdit={onCancelEdit}
                    />
                ) : (
                    <>
                        <div className={`chat-bubble ${isUser ? 'chat-bubble-user' : 'chat-bubble-ai'}`}>
                            {isUser ? (
                                <div className="chat-bubble-content">
                                    {variant.content.split('\n').map((line, i) => (
                                        <span key={i}>
                      {line}
                                            {i < variant.content.split('\n').length - 1 && <br/>}
                    </span>
                                    ))}
                                </div>
                            ) : (
                                <div className="chat-bubble-content">
                                    <Markdown
                                        key={`${message.id}-${message.activeVariant}`}
                                        content={variant.content}
                                        blocks={variant.blocks}
                                        deferHeavyRendering={true}
                                    />
                                </div>
                            )}
                        </div>
                        {showContinue && (
                            <button type="button" className="ai-chat-continue-btn" onClick={onContinue}>
                                <Play size={14} />
                                <span>Continue</span>
                            </button>
                        )}
                        <div className="chat-message-actions">
                            <span className="chat-timestamp">{formatTime(variant.timestamp)}</span>
                            {hasVariants && (
                                <div className="chat-variant-nav">
                                    <button
                                        onClick={() => onVariantChange(message.id, 'prev')}
                                        disabled={message.activeVariant === 0}
                                        title="Previous"
                                    >
                                        <ChevronLeft size={12}/>
                                    </button>
                                    <span>
                    {message.activeVariant + 1}/{message.variants.length}
                  </span>
                                    <button
                                        onClick={() => onVariantChange(message.id, 'next')}
                                        disabled={message.activeVariant === message.variants.length - 1}
                                        title="Next"
                                    >
                                        <ChevronRight size={12}/>
                                    </button>
                                </div>
                            )}
                            {isUser && (
                                <button
                                    className="chat-action-btn"
                                    onClick={() => onStartEdit(message.id)}
                                    title="Edit"
                                >
                                    <Pencil size={12}/>
                                </button>
                            )}
                            {
                                <button
                                    className="chat-action-btn"
                                    onClick={() => onCopy(message.id, variant.content)}
                                    title={isCopied ? 'Copied' : 'Copy'}
                                >
                                    {isCopied ? <Check size={12}/> : <Copy size={12}/>}
                                </button>
                            }
                        </div>
                    </>
                )}
            </div>
        </div>
    )
})

export interface AIChatHandle {
    copyByIndex(): Promise<boolean>

    pasteAsAssistant(): Promise<boolean>

    getResolvedUserIndex(): number

    getMessages(): ChatMessage[]

    getMode(): string

    getTaskId(): string

    setMode(mode: string): void

    loadChat(messages: ChatMessage[], mode?: string, chatId?: string, taskId?: string): void

    runTask(
      description: string,
      taskId?: string,
      contextId?: number,
      files?: string[],
      mode?: string,
      features?: number[]
    ): Promise<boolean>
}

interface AIChatProps {
    onNewChat?: () => void
    onMessagesChange?: (messages: ChatMessage[], mode: string, taskId: string) => void
    onUserSend?: () => void
    onContextResolved?: (contextId: string) => void | Promise<void>
    graphAvailable?: boolean
    onClearSelections?: () => Promise<void>
    onSelectFiles?: (paths: string[], checked: boolean) => Promise<void>
}

const AIChat = forwardRef<AIChatHandle, AIChatProps>(function AIChat(
    {onNewChat, onMessagesChange, onUserSend, onContextResolved, graphAvailable, onClearSelections, onSelectFiles},
    ref
): React.JSX.Element {
    const [messages, setMessages] = useState<ChatMessage[]>([])
    const [input, setInput] = useState('')
    const [editingId, setEditingId] = useState<string | null>(null)
    const [copiedId, setCopiedId] = useState<string | null>(null)
    const [mode, setMode] = useState<ChatMode>('Coding')
    const [chatModes, setChatModes] = useState<ChatModeInfo[]>([])
    const [taskId, setTaskId] = useState('')
    const [isAwaitingResponse, setIsAwaitingResponse] = useState(false)
    const [chatId, setChatId] = useState<string | undefined>(undefined)
    const [isAutoSelecting, setIsAutoSelecting] = useState(false)
    const scrollContainerRef = useRef<HTMLDivElement>(null)
    const inputRef = useRef<HTMLTextAreaElement>(null)
    const copyTimeoutRef = useRef<number | null>(null)
    const isLoadingRef = useRef(false)
    const messagesRef = useRef<ChatMessage[]>([])
    const inputValueRef = useRef('')
    const onMessagesChangeRef = useRef(onMessagesChange)
    const onUserSendRef = useRef(onUserSend)
    const onContextResolvedRef = useRef(onContextResolved)
    const modeRef = useRef(mode)
    const taskIdRef = useRef('')
    const chatIdRef = useRef<string | undefined>(undefined)
    const pendingSaveRef = useRef<{ messages: ChatMessage[]; mode: string; taskId: string } | null>(
        null
    )
    const isNearBottomRef = useRef(true)
    const loadChatGenerationRef = useRef(0)
    const resizeTextarea = useAutoResizeTextarea()
    const {workspace, workspaceId} = useWorkspace()
    const {settings} = useSettings()
    const {withLoading} = useLoading()
    const settingsRef = useRef(settings)
    const workspaceRef = useRef({workspace, workspaceId})
    useEffect(() => {
        workspaceRef.current = {workspace, workspaceId}
    }, [workspace, workspaceId])

    const MODE_TO_INT: Record<string, number> = {Automatic: 0, Planning: 1, Coding: 2, SubAgent: 3, Testing: 4, Initialize: 5, Docs: 6}

    const refreshMessagesFromBackend = useCallback(async (): Promise<void> => {
      const currentChatId = chatIdRef.current
      if (!currentChatId) return
      const contextId = parseInt(currentChatId, 10)
      if (Number.isNaN(contextId)) return

      const conversation = await fetchActiveConversation(contextId)
      const mapped = await conversationToMessages(conversation)

      messagesRef.current = mapped
      setMessages(mapped)
    }, [])

    const persistModeToWorkspace = useCallback((modeLabel: string): void => {
        const wsId = workspaceRef.current.workspaceId
        if (wsId) {
            const modeInt = MODE_TO_INT[modeLabel] ?? 0
            apiPost('/workspace/update-mode', {WorkspaceId: wsId, Mode: modeInt}).catch((e) =>
                console.error('Failed to persist mode to workspace:', e)
            )
        }
    }, [])

    const handleModeChange = useCallback((newMode: ChatMode): void => {
        setMode(newMode)
        const wsId = workspaceRef.current.workspaceId
        if (wsId) {
            const modeInt = MODE_TO_INT[newMode] ?? 0
            const ctxId = chatIdRef.current ? parseInt(chatIdRef.current, 10) : null
            setPromptMode(wsId, modeInt, ctxId).catch((e) => console.error('Failed to set mode:', e))
        }
        persistModeToWorkspace(newMode)
    }, [persistModeToWorkspace])

    useEffect(() => {
        fetchChatModes()
            .then(setChatModes)
            .catch(() => {
            })
    }, [])

    const virtualItemCount = messages.length + (isAwaitingResponse ? 1 : 0)

    const estimateSize = useCallback(
        (index: number): number => {
            if (index >= messages.length) {
                return 60
            }
            const message = messages[index]
            if (!message) return 80

            const variant = message.variants[message.activeVariant]
            const content = variant?.content ?? ''

            const newlineCount = (content.match(/\n/g) || []).length
            const estimatedLinesFromLength = Math.ceil(content.length / 45)
            const totalLines = Math.max(newlineCount + 1, estimatedLinesFromLength)

            let height = 56 + totalLines * 22

            if (message.variants.length > 1) {
                height += 24
            }

            if (message.role === 'assistant') {
                height += 16
            }

            return Math.max(60, Math.min(height, 1200))
        },
        [messages]
    )

    // eslint-disable-next-line react-hooks/incompatible-library
    const virtualizer = useVirtualizer({
        count: virtualItemCount,
        getScrollElement: () => scrollContainerRef.current,
        estimateSize,
        overscan: 5
    })
    const virtualizerRef = useRef(virtualizer)
    virtualizerRef.current = virtualizer

    const handleScroll = useCallback(() => {
        const el = scrollContainerRef.current
        if (!el) return
        const distanceFromBottom = el.scrollHeight - el.scrollTop - el.clientHeight
        isNearBottomRef.current = distanceFromBottom < NEAR_BOTTOM_THRESHOLD
    }, [])

    useEffect(() => {
        messagesRef.current = messages
    }, [messages])

    useEffect(() => {
        inputValueRef.current = input
    }, [input])

    useEffect(() => {
        onMessagesChangeRef.current = onMessagesChange
    }, [onMessagesChange])

    useEffect(() => {
        onUserSendRef.current = onUserSend
    }, [onUserSend])

    useEffect(() => {
        onContextResolvedRef.current = onContextResolved
    }, [onContextResolved])

    useEffect(() => {
        modeRef.current = mode
    }, [mode])

    useEffect(() => {
        settingsRef.current = settings
    }, [settings])

    useEffect(() => {
        taskIdRef.current = taskId
    }, [taskId])

    useEffect(() => {
        chatIdRef.current = chatId
    }, [chatId])

    useEffect(() => {
        if (isLoadingRef.current) return
        if (messages.length === 0) return
        const pending = {messages, mode: modeRef.current, taskId: taskIdRef.current}
        pendingSaveRef.current = pending
        const timeout = setTimeout(() => {
            pendingSaveRef.current = null
            onMessagesChangeRef.current?.(pending.messages, pending.mode, pending.taskId)
        }, 300)
        return () => {
            clearTimeout(timeout)
            if (pendingSaveRef.current) {
                const toFlush = pendingSaveRef.current
                pendingSaveRef.current = null
                onMessagesChangeRef.current?.(toFlush.messages, toFlush.mode, toFlush.taskId)
            }
        }
    }, [messages, taskId])

    useEffect(() => {
        if (!isNearBottomRef.current) return
        if (virtualItemCount > 0) {
            virtualizerRef.current.scrollToIndex(virtualItemCount - 1, {align: 'end'})
        }
    }, [virtualItemCount])

    useEffect(() => {
        if (messages.length === 0) {
            inputRef.current?.focus()
        }
    }, [messages.length])

    useEffect(() => {
        inputRef.current?.focus()
    }, [])

    useEffect(() => {
        return () => {
            if (copyTimeoutRef.current) {
                clearTimeout(copyTimeoutRef.current)
            }
        }
    }, [])

    useImperativeHandle(ref, () => {
        return {
            getResolvedUserIndex(): number {
                const userMessages = messagesRef.current.filter((m) => m.role === 'user')
                let count = userMessages.length
                if (inputValueRef.current.trim()) {
                    count++
                }
                if (count === 0) return 0
                return count - 1
            },
            getMessages(): ChatMessage[] {
                return messagesRef.current
            },
            getMode(): string {
                return modeRef.current
            },
            getTaskId(): string {
                return taskIdRef.current
            },
            setMode(newMode: string): void {
                setMode(newMode)
                const wsId = workspaceRef.current.workspaceId
                if (wsId) {
                    const modeInt = MODE_TO_INT[newMode] ?? 0
                    const ctxId = chatIdRef.current ? parseInt(chatIdRef.current, 10) : null
                    setPromptMode(wsId, modeInt, ctxId).catch((e) => console.error('Failed to set mode:', e))
                }
                persistModeToWorkspace(newMode)
            },
            loadChat(
                newMessages: ChatMessage[],
                newMode?: string,
                newChatId?: string,
                newTaskId?: string
            ): void {
                const generation = ++loadChatGenerationRef.current
                isLoadingRef.current = true
                setInput('')
                inputValueRef.current = ''
                if (inputRef.current) {
                    inputRef.current.style.height = 'auto'
                }
                setEditingId(null)
                setCopiedId(null)
                setIsAwaitingResponse(false)
                if (newMode !== undefined) {
                    setMode(newMode)
                    modeRef.current = newMode
                }
                if (newChatId !== undefined) {
                    setChatId(newChatId)
                    chatIdRef.current = newChatId
                    const wsId = workspaceRef.current.workspaceId
                    if (wsId) {
                        verifyContextBlocks(parseInt(newChatId, 10), wsId).catch(() => {})
                    }
                } else {
                    setChatId(undefined)
                    chatIdRef.current = undefined
                }
                setTaskId(newTaskId || '')
                taskIdRef.current = newTaskId || ''
                setMessages(newMessages)
                messagesRef.current = newMessages
                isNearBottomRef.current = true

                if (newMessages.length === 0) {
                    setTimeout(() => {
                        if (loadChatGenerationRef.current === generation) {
                            isLoadingRef.current = false
                        }
                    }, 0)
                    return
                }

                requestAnimationFrame(() => {
                    let attempts = 0
                    const maxAttempts = 40
                    let lastTotalSize = 0
                    let stableFrames = 0

                    const checkAndScroll = (): void => {
                        if (loadChatGenerationRef.current !== generation) return
                        attempts++
                        const currentCount = virtualizerRef.current.options.count
                        const currentTotalSize = virtualizerRef.current.getTotalSize()

                        if (currentCount >= newMessages.length && currentTotalSize > 0) {
                            if (currentTotalSize === lastTotalSize) {
                                stableFrames++
                            } else {
                                stableFrames = 0
                            }
                        }
                        lastTotalSize = currentTotalSize

                        if (stableFrames >= 2 || attempts >= maxAttempts) {
                            isLoadingRef.current = false
                            virtualizerRef.current.scrollToIndex(newMessages.length - 1, {
                                align: 'end',
                                behavior: 'auto'
                            })
                        } else {
                            requestAnimationFrame(checkAndScroll)
                        }
                    }

                    requestAnimationFrame(checkAndScroll)
                })
            },
            async copyByIndex(): Promise<boolean> {
                const wsId = workspaceRef.current.workspaceId
                if (!wsId) return false

                const trimmed = inputValueRef.current.trim()
                if (trimmed) {
                    try {
                        const currentCtxId = chatIdRef.current ? parseInt(chatIdRef.current, 10) : null
                        const result = await sendMessage(wsId, trimmed, currentCtxId)
                        const ctxIdStr = String(result.contextId)
                        setChatId(ctxIdStr)
                        chatIdRef.current = ctxIdStr
                        onContextResolvedRef.current?.(ctxIdStr)

                        const userMessage: ChatMessage = {
                            id: `u-${result.variantId}`,
                            role: 'user',
                            variants: [{content: trimmed, timestamp: new Date()}],
                            activeVariant: 0
                        }

                        setInput('')
                        if (inputRef.current) {
                            inputRef.current.style.height = 'auto'
                        }
                        inputValueRef.current = ''
                        setIsAwaitingResponse(true)
                        const newMessages = [...messagesRef.current, userMessage]
                        messagesRef.current = newMessages
                        setMessages(newMessages)
                        setTimeout(() => onUserSendRef.current?.(), 0)

                        const {prompt: promptText} = await withLoading(() => buildPrompt(wsId, result.contextId))
                        await clipboardWriteText(promptText)
                        return true
                    } catch {
                        return false
                    }
                }

                try {
                    const currentCtxId = chatIdRef.current ? parseInt(chatIdRef.current, 10) : null
                    const {prompt: promptText} = await withLoading(() => buildPrompt(wsId, currentCtxId))
                    await clipboardWriteText(promptText)
                    return true
                } catch {
                    return false
                }
            },
            async runTask(
              description: string,
              newTaskId?: string,
              contextId?: number,
              files?: string[],
              modeLabel?: string,
              features?: number[]
            ): Promise<boolean> {
                const targetMode = modeLabel || 'Coding'
                setMode(targetMode)
                modeRef.current = targetMode
                setTaskId(newTaskId || '')
                taskIdRef.current = newTaskId || ''

                const wsId = workspaceRef.current.workspaceId
                if (!wsId) return false

                try {
                    const currentCtxId = contextId ?? (chatIdRef.current ? parseInt(chatIdRef.current, 10) : null)
                    const sent = await sendMessage(wsId, description, currentCtxId)
                    const ctxIdStr = String(sent.contextId)
                    setChatId(ctxIdStr)
                    chatIdRef.current = ctxIdStr
                    onContextResolvedRef.current?.(ctxIdStr)

                    if (files && files.length > 0) {
                        await apiPost(`/chat/context/${sent.contextId}/file-state/batch-set`, {
                            ContextId: sent.contextId,
                            States: files.map((p) => ({ RelativePath: p, Tag: 0 }))
                        })
                    }

                    if (features && features.length > 0) {
                        await apiPost(`/chat/context/${sent.contextId}/feature-state/batch-set`, {
                            ContextId: sent.contextId,
                            States: features.map((f) => ({ Feature: f, Tag: 0 }))
                        })
                    }

                    const userMessage: ChatMessage = {
                        id: `u-${sent.variantId}`,
                        role: 'user',
                        variants: [{content: description, timestamp: new Date()}],
                        activeVariant: 0
                    }
                    const newMessages = [...messagesRef.current, userMessage]
                    messagesRef.current = newMessages
                    setMessages(newMessages)
                    setIsAwaitingResponse(true)

                    const {prompt: promptText} = await withLoading(() => buildPrompt(wsId, sent.contextId))
                    await clipboardWriteText(promptText)
                    return true
                } catch {
                    return false
                }
            },
            async pasteAsAssistant(): Promise<boolean> {
                try {
                    const text = await clipboardReadText()
                    if (!text) return false
                    setIsAwaitingResponse(false)

                    const wsId = workspaceRef.current.workspaceId
                    let blocks: ContentBlock[] | undefined = undefined
                    let newVariantId: number | undefined = undefined

                    if (wsId) {
                        try {
                            let contextId: number | null = null
                            const currentChatId = chatIdRef.current
                            if (currentChatId) {
                                contextId = parseInt(currentChatId, 10)
                            }
                            if (contextId !== null) {
                                const conversation = await fetchActiveConversation(contextId)
                                const lastUserVariant = [...conversation].reverse().find((v) => v.role === 0)
                                if (lastUserVariant) {
                                    const result = await addAIVariant(lastUserVariant.id, wsId, text)
                                    newVariantId = result.variantId
                                    blocks = await apiGet<ContentBlock[]>(`/block/variant/${result.variantId}`)
                                    verifyContextBlocks(contextId, wsId).catch(() => {})
                                }
                            }
                        } catch (e) {
                            console.error('Failed to process AI variant on backend, falling back to raw text', e)
                        }
                    }

                    setMessages((prev) => {
                        const last = prev[prev.length - 1]
                        if (last && last.role === 'assistant') {
                            const updated = [...prev]
                            const updatedLast = {...last}
                            updatedLast.variants = [
                                ...updatedLast.variants,
                                {content: text, timestamp: new Date(), blocks, variantId: newVariantId}
                            ]
                            updatedLast.activeVariant = updatedLast.variants.length - 1
                            updated[updated.length - 1] = updatedLast
                            return updated
                        }
                        const aiMessage: ChatMessage = {
                            id: generateId(),
                            role: 'assistant',
                            variants: [{content: text, timestamp: new Date(), blocks, variantId: newVariantId}],
                            activeVariant: 0
                        }
                        return [...prev, aiMessage]
                    })
                    setTimeout(() => inputRef.current?.focus(), 0)
                    return true
                } catch {
                    return false
                }
            }
        }
    }, [mode])

    const handleSend = async (): Promise<void> => {
        const trimmed = input.trim()
        if (!trimmed) return

        const wsId = workspaceRef.current.workspaceId
        if (!wsId) return

        const currentCtxId = chatIdRef.current ? parseInt(chatIdRef.current, 10) : null

        let resolvedCtxId: number
        let resolvedVariantId: number
        try {
            const result = await sendMessage(wsId, trimmed, currentCtxId)
            resolvedCtxId = result.contextId
            resolvedVariantId = result.variantId
        } catch (e) {
            console.error('Failed to send message:', e)
            return
        }

        const ctxIdStr = String(resolvedCtxId)
        setChatId(ctxIdStr)
        chatIdRef.current = ctxIdStr
        try {
          await onContextResolvedRef.current?.(ctxIdStr)
        } catch (e) {
          console.error('Failed to resolve context:', e)
        }

        const userMessage: ChatMessage = {
            id: `u-${resolvedVariantId}`,
            role: 'user',
            variants: [{content: trimmed, timestamp: new Date()}],
            activeVariant: 0
        }

        setInput('')
        if (inputRef.current) {
            inputRef.current.style.height = 'auto'
        }
        inputValueRef.current = ''
        setIsAwaitingResponse(true)
        const newMessages = [...messagesRef.current, userMessage]
        messagesRef.current = newMessages
        setMessages(newMessages)
        if (settings.autoCopy) {
          try {
            const { prompt: promptText } = await withLoading(() => buildPrompt(wsId, resolvedCtxId))
            await clipboardWriteText(promptText)
          } catch (e) {
            console.error('Failed to build/copy prompt:', e)
          }
        }
        setTimeout(() => onUserSendRef.current?.(), 0)
    }

    const handleEditSave = useCallback(async (messageId: string, newContent: string): Promise<void> => {
        const trimmed = newContent.trim()
        if (!trimmed) return
        setEditingId(null)

        const parsedId = parseInt(messageId.replace(/^[ua]-/, ''), 10)
        if (!Number.isNaN(parsedId)) {
            try {
                await editUserVariantText(parsedId, trimmed)
            } catch (e) {
                console.error('Failed to save edit to backend:', e)
                return
            }
        }

        setIsAwaitingResponse(true)
        try {
            await refreshMessagesFromBackend()
        } catch (e) {
            console.error('Failed to refresh conversation after edit:', e)
        }
        setTimeout(() => onUserSendRef.current?.(), 0)
    }, [refreshMessagesFromBackend])

    const handleVariantChange = useCallback(async (messageId: string, direction: 'prev' | 'next'): Promise<void> => {
        const prev = messagesRef.current
        const idx = prev.findIndex((m) => m.id === messageId)
        if (idx === -1) return
        const msg = prev[idx]
        let nextActive = msg.activeVariant
        if (direction === 'prev' && msg.activeVariant > 0) {
            nextActive--
        } else if (direction === 'next' && msg.activeVariant < msg.variants.length - 1) {
            nextActive++
        } else {
            return
        }

        const nextVariant = msg.variants[nextActive]

        const updated = [...prev]
        updated[idx] = {...msg, activeVariant: nextActive}
        messagesRef.current = updated
        setMessages(updated)

        if (nextVariant?.variantId != null) {
            try {
                await setVariantActive(nextVariant.variantId, msg.role === 'user' ? 0 : 1)
                await refreshMessagesFromBackend()
            } catch (e) {
                console.error('Failed to set active variant:', e)
            }
        }
    }, [refreshMessagesFromBackend])

    const handleNewChat = useCallback((): void => {
        if (copyTimeoutRef.current) {
            clearTimeout(copyTimeoutRef.current)
            copyTimeoutRef.current = null
        }
        onNewChat?.()
    }, [onNewChat])

    const handleCopy = useCallback(async (messageId: string, content: string): Promise<void> => {
        try {
            await clipboardWriteText(content)
            setCopiedId(messageId)
            if (copyTimeoutRef.current) {
                clearTimeout(copyTimeoutRef.current)
            }
            copyTimeoutRef.current = window.setTimeout(() => {
                setCopiedId((prev) => (prev === messageId ? null : prev))
            }, 1500)
        } catch {
            /* ignore clipboard errors */
        }
    }, [])

    const handleCancelEdit = useCallback(() => setEditingId(null), [])

    const handleKeyDown = (e: React.KeyboardEvent<HTMLTextAreaElement>): void => {
        if (e.key === 'Enter' && !e.shiftKey) {
            e.preventDefault()
            handleSend()
        }
    }

    const handleTextareaInput = (e: React.ChangeEvent<HTMLTextAreaElement>): void => {
        setInput(e.target.value)
        resizeTextarea(e.target)
    }

    const handleAutoSelectAndSend = async (): Promise<void> => {
        const trimmed = input.trim()
        if (!trimmed || isAutoSelecting) return
        const wsId = workspaceRef.current.workspaceId
        if (!wsId) return
        setIsAutoSelecting(true)
        try {
            await onClearSelections?.()
            try {
                const paths = await queryGraphFiles(wsId, trimmed)
                if (paths.length > 0) await onSelectFiles?.(paths, true)
            } catch (e) {
                console.error('Graph auto-select failed, sending anyway:', e)
            }
        } finally {
            setIsAutoSelecting(false)
        }
        await handleSend()
    }

    const showContinue = useMemo(() => {
        if (input.trim()) return false
        if (messages.length === 0) return false
        const last = messages[messages.length - 1]
        if (last.role !== 'assistant') return false
        const blocks = last.variants[last.activeVariant]?.blocks ?? []
        return blocks.some((block) => RUNNABLE_BLOCK_TYPES.has(block.blockType))
    }, [messages, input])

      const handleContinue = useCallback(async (): Promise<void> => {
    const last = messagesRef.current[messagesRef.current.length - 1]
    if (!last || last.role !== 'assistant') return

    await new Promise<void>((resolve) => {
      let settled = false
      let timeoutId: number | undefined
      let pending = 0
      const finish = (): void => {
        if (settled) return
        pending--
        if (pending > 0) return
        settled = true
        window.removeEventListener('run-all-complete', finish)
        if (timeoutId !== undefined) window.clearTimeout(timeoutId)
        resolve()
      }
      window.addEventListener('run-all-complete', finish)
      const detail: { handled?: boolean; pending?: number } = {}
      window.dispatchEvent(new CustomEvent('trigger-run-all', { detail }))
      pending = detail.pending ?? 0
      if (pending === 0) {
        finish()
      } else {
        timeoutId = window.setTimeout(() => {
          if (settled) return
          settled = true
          window.removeEventListener('run-all-complete', finish)
          resolve()
        }, 30000)
      }
    })

    const wsId = workspaceRef.current.workspaceId
    if (!wsId) return

    const currentCtxId = chatIdRef.current ? parseInt(chatIdRef.current, 10) : null
    let resolvedCtxId: number
    let resolvedMsgId: number
    try {
      const result = await sendMessage(wsId, 'Continue', currentCtxId)
      resolvedCtxId = result.contextId
      resolvedMsgId = result.variantId
    } catch (e) {
      console.error('Failed to send continue message:', e)
      return
    }

    const ctxIdStr = String(resolvedCtxId)
    setChatId(ctxIdStr)
    chatIdRef.current = ctxIdStr
    onContextResolvedRef.current?.(ctxIdStr)

    const userMessage: ChatMessage = {
      id: `u-${resolvedMsgId}`,
      role: 'user',
      variants: [{ content: 'Continue', timestamp: new Date() }],
      activeVariant: 0
    }

    setIsAwaitingResponse(true)
    const newMessages = [...messagesRef.current, userMessage]
    messagesRef.current = newMessages
    setMessages(newMessages)
    try {
      const { prompt: promptText } = await withLoading(() => buildPrompt(wsId, resolvedCtxId))
      await clipboardWriteText(promptText)
    } catch (e) {
      console.error('Failed to build/copy prompt:', e)
    }
    setTimeout(() => onUserSendRef.current?.(), 0)
  }, [withLoading])

    const isChatMode = messages.length > 0
    const typedWelcome = useTypingAnimation(WELCOME_LINES, !isChatMode)

    if (!isChatMode) {
        return (
            <div className="ai-chat ai-chat-welcome">
                <ContextMenu/>
                <div className="ai-chat-welcome-content">
                    <div className="ai-chat-welcome-icon">
                        <img src={fireAnimation} alt="" width={64} height={64}/>
                    </div>
                    <p className="ai-chat-welcome-tagline">
                        {typedWelcome.text}
                        {typedWelcome.glitch && (
                            <span className="typing-glitch" aria-hidden="true">
                {typedWelcome.glitch}
              </span>
                        )}
                        <span
                            className={`typing-cursor typing-cursor--${typedWelcome.state}`}
                            aria-hidden="true"
                        />
                    </p>
                </div>
                <div className="ai-chat-input-bar ai-chat-input-bar-centered">
                    <div className="ai-chat-input-wrapper">
            <textarea
                ref={inputRef}
                className="ai-chat-input"
                placeholder="Type a message..."
                value={input}
                onChange={handleTextareaInput}
                onKeyDown={handleKeyDown}
                rows={1}
            />
                        <div className="ai-chat-input-footer">
                            <ModeSelector mode={mode} modes={chatModes} onChange={handleModeChange}/>
                            <div className="ai-chat-send-row">
                                <button
                                    type="button"
                                    className="ai-chat-send-btn"
                                    onClick={handleSend}
                                    disabled={isAutoSelecting || isAwaitingResponse || !input.trim()}
                                >
                                    Send
                                </button>
                                {graphAvailable && (
                                    <button
                                        type="button"
                                        className="ai-chat-send-btn ai-chat-send-btn-primary"
                                        onClick={handleAutoSelectAndSend}
                                        disabled={isAutoSelecting || isAwaitingResponse || !input.trim()}
                                    >
                                        {isAutoSelecting ? 'Selecting…' : 'Auto Select & Send'}
                                    </button>
                                )}
                            </div>
                        </div>
                    </div>
                </div>
            </div>
        )
    }

    return (
        <div className="ai-chat">
            <ContextMenu/>
            <div className="ai-chat-header">
                <div className="ai-chat-header-left">
                    <Bot size={14}/>
                    <span>AI Assistant</span>
                    <span className="ai-chat-mode-badge">{mode}</span>
                </div>
                <div className="ai-chat-header-actions">
                    <button onClick={handleNewChat} title="New Chat">
                        <Plus size={14}/>
                    </button>
                </div>
            </div>
            <div ref={scrollContainerRef} className="ai-chat-messages" onScroll={handleScroll}>
                <div
                    style={{
                        height: virtualizer.getTotalSize(),
                        width: '100%',
                        position: 'relative'
                    }}
                >
                    {virtualizer.getVirtualItems().map((virtualRow) => {
                        const isTypingRow = virtualRow.index === messages.length
                        const rowKey = isTypingRow ? 'typing' : messages[virtualRow.index].id
                        const isUserRow = !isTypingRow && messages[virtualRow.index].role === 'user'
                        return (
                            <div
                                key={rowKey}
                                data-index={virtualRow.index}
                                ref={virtualizer.measureElement}
                                className={`flex ${isUserRow ? 'justify-end' : 'justify-start'}`}
                                style={{
                                    position: 'absolute',
                                    top: 0,
                                    left: 0,
                                    width: '100%',
                                    transform: `translateY(${virtualRow.start}px)`,
                                    paddingBottom: '1rem'
                                }}
                            >
                                {isTypingRow ? (
                                    <TypingIndicator/>
                                ) : (
                                    <MessageBubble
                                        message={messages[virtualRow.index]}
                                        isEditing={editingId === messages[virtualRow.index].id}
                                        isCopied={copiedId === messages[virtualRow.index].id}
                                        onVariantChange={handleVariantChange}
                                        onEdit={handleEditSave}
                                        onStartEdit={setEditingId}
                                        onCancelEdit={handleCancelEdit}
                                        onCopy={handleCopy}
                                        showContinue={showContinue && !isAwaitingResponse && virtualRow.index === messages.length - 1}
                                        onContinue={handleContinue}
                                    />
                                )}
                            </div>
                        )
                    })}
                </div>
            </div>
            <div className="ai-chat-input-bar ai-chat-input-bar-floating">
                <div className="ai-chat-input-wrapper">
          <textarea
              ref={inputRef}
              className="ai-chat-input"
              placeholder="Type a message..."
              value={input}
              onChange={handleTextareaInput}
              onKeyDown={handleKeyDown}
              rows={1}
          />
                    <div className="ai-chat-input-footer">
                        <div className="ai-chat-send-row">
                            <button
                                type="button"
                                className="ai-chat-send-btn"
                                onClick={handleSend}
                                disabled={isAutoSelecting || isAwaitingResponse || !input.trim()}
                            >
                                Send
                            </button>
                            {graphAvailable && (
                                <button
                                    type="button"
                                    className="ai-chat-send-btn ai-chat-send-btn-primary"
                                    onClick={handleAutoSelectAndSend}
                                    disabled={isAutoSelecting || isAwaitingResponse || !input.trim()}
                                >
                                    {isAutoSelecting ? 'Selecting…' : 'Auto Select & Send'}
                                </button>
                            )}
                        </div>
                    </div>
                </div>
            </div>
        </div>
    )
})

export default AIChat
