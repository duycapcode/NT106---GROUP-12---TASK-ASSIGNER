import { API_ORIGIN, getAccessToken } from '@/features/auth/services/api'
import type { NotificationDto } from '@/services/NotificationService'
import type { ChannelMessageDto } from '@/services/ProjectService'

export type ChatRealtimeEvent =
  | { type: 'OnlineUsersSnapshot'; userIds: string[] }
  | { type: 'PresenceChanged'; userId: string; status: 'online' | 'offline' }
  | { type: 'MessageCreated'; message: ChannelMessageDto }
  | { type: 'MessageUpdated'; message: ChannelMessageDto }
  | { type: 'MessageDeleted'; projectId: number; channelId: number; messageId: number }
  | { type: 'MessagePinned'; projectId: number; channelId: number; messageId: number; pinned: boolean }
  | {
      type: 'MessageReactionsUpdated'
      projectId: number
      channelId: number
      messageId: number
      reactions: { emoji: string; userIds: string[] }[]
    }
  | { type: 'TypingChanged'; projectId: number; channelId: number; userId: string; isTyping: boolean }
  | { type: 'ReadStateUpdated'; projectId: number; channelId: number; lastReadAt: string }
  | { type: 'ProjectMuteUpdated'; projectId: number; muted: boolean }
  | { type: 'ProjectUpdated'; projectId: number }
  | { type: 'CalendarUpdated'; eventId: number }
  | {
      type: 'UserProfileUpdated'
      userId: string
      username: string
      jobTitle?: string
      avatarUrl?: string | null
    }
  | {
      type: 'UserPreferencesUpdated'
      theme: 'dark' | 'light'
      accent: string
      notifications: { taskReminders: boolean; mentions: boolean }
    }
  | { type: 'NotificationCreated'; notification: NotificationDto }
  | { type: 'NotificationsRead'; notificationId?: number; all: boolean }
  | { type: 'TasksUpdated'; projectId: number }
  | { type: 'Reconnected' }

type Listener = (event: ChatRealtimeEvent) => void

const RS = '\x1e'

class ChatRealtimeClient {
  private ws: WebSocket | null = null
  private handshaked = false
  private desired = false
  private attempt = 0
  private retryTimer: ReturnType<typeof setTimeout> | null = null
  private pingTimer: ReturnType<typeof setInterval> | null = null
  private listeners = new Set<Listener>()
  private generation = 0

  on(listener: Listener): () => void {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  private emit(event: ChatRealtimeEvent): void {
    for (const fn of this.listeners) {
      try {
        fn(event)
      } catch (e) {
        console.error('[ChatRealtime]', e)
      }
    }
  }

  connect(): void {
    if (typeof WebSocket === 'undefined') return
    if (this.desired && (this.ws?.readyState === WebSocket.OPEN || this.ws?.readyState === WebSocket.CONNECTING)) {
      return
    }
    this.desired = true
    this.clearTimers()
    void this.openSocket(++this.generation)
  }

  disconnect(): void {
    this.desired = false
    this.generation++
    this.attempt = 0
    this.clearTimers()
    this.handshaked = false
    if (this.ws) {
      const sock = this.ws
      this.ws = null
      try {
        sock.close()
      } catch {
        // bỏ qua
      }
    }
  }

  invoke(target: string, ...args: unknown[]): void {
    if (!this.ws || this.ws.readyState !== WebSocket.OPEN || !this.handshaked) return
    const frame = JSON.stringify({ type: 1, target, arguments: args }) + RS
    try {
      this.ws.send(frame)
    } catch {
      // bỏ qua khi socket đang đóng
    }
  }

  private clearTimers(): void {
    if (this.retryTimer) {
      clearTimeout(this.retryTimer)
      this.retryTimer = null
    }
    if (this.pingTimer) {
      clearInterval(this.pingTimer)
      this.pingTimer = null
    }
  }

  private async openSocket(gen: number): Promise<void> {
    if (!this.desired || gen !== this.generation) return

    let token: string
    try {
      token = await getAccessToken()
    } catch {
      this.scheduleReconnect(gen)
      return
    }
    if (!this.desired || gen !== this.generation) return

    const wsOrigin = API_ORIGIN.replace(/^http/i, 'ws')
    const url = `${wsOrigin}/hubs/chat?access_token=${encodeURIComponent(token)}`

    let sock: WebSocket
    try {
      sock = new WebSocket(url)
    } catch {
      this.scheduleReconnect(gen)
      return
    }
    this.ws = sock
    this.handshaked = false
    let reconnecting = this.attempt > 0
    let buffer = ''

    sock.onopen = () => {
      if (gen !== this.generation || this.ws !== sock) return
      sock.send(JSON.stringify({ protocol: 'json', version: 1 }) + RS)
    }

    sock.onmessage = (ev) => {
      if (gen !== this.generation || this.ws !== sock || typeof ev.data !== 'string') return
      buffer += ev.data
      const frames = buffer.split(RS)
      buffer = frames.pop() ?? ''

      for (const raw of frames) {
        if (!raw) continue
        let msg: Record<string, unknown>
        try {
          msg = JSON.parse(raw) as Record<string, unknown>
        } catch {
          continue
        }

        if (!this.handshaked) {
          if (msg.error) {
            sock.close()
            return
          }
          this.handshaked = true
          this.attempt = 0
          this.pingTimer = setInterval(() => {
            if (this.ws?.readyState === WebSocket.OPEN && this.handshaked) {
              try {
                this.ws.send(`{"type":6}${RS}`)
              } catch {
                // bỏ qua
              }
            }
          }, 15_000)
          if (reconnecting) {
            reconnecting = false
            this.emit({ type: 'Reconnected' })
          }
          continue
        }

        if (msg.type === 1 && typeof msg.target === 'string') {
          this.handleInvocation(msg.target, Array.isArray(msg.arguments) ? msg.arguments : [])
        } else if (msg.type === 7) {
          sock.close()
        }
      }
    }

    sock.onclose = () => {
      if (this.ws === sock) this.ws = null
      this.handshaked = false
      if (this.pingTimer) {
        clearInterval(this.pingTimer)
        this.pingTimer = null
      }
      if (this.desired && gen === this.generation) {
        this.scheduleReconnect(gen)
      }
    }

    sock.onerror = () => {
      // onclose sẽ xử lý reconnect
    }
  }

  private scheduleReconnect(gen: number): void {
    if (!this.desired || gen !== this.generation || this.retryTimer) return
    const delay = Math.min(15_000, 1000 * 2 ** Math.min(this.attempt, 4))
    this.attempt++
    this.retryTimer = setTimeout(() => {
      this.retryTimer = null
      void this.openSocket(gen)
    }, delay)
  }

  private handleInvocation(target: string, args: unknown[]): void {
    switch (target) {
      case 'OnlineUsersSnapshot':
        if (Array.isArray(args[0])) this.emit({ type: 'OnlineUsersSnapshot', userIds: args[0] as string[] })
        break
      case 'PresenceChanged': {
        const p = args[0] as { userId?: string; status?: string } | undefined
        if (p?.userId && (p.status === 'online' || p.status === 'offline')) {
          this.emit({ type: 'PresenceChanged', userId: p.userId, status: p.status })
        }
        break
      }
      case 'MessageCreated':
        if (args[0]) this.emit({ type: 'MessageCreated', message: args[0] as ChannelMessageDto })
        break
      case 'MessageUpdated':
        if (args[0]) this.emit({ type: 'MessageUpdated', message: args[0] as ChannelMessageDto })
        break
      case 'MessageDeleted': {
        const p = args[0] as { projectId: number; channelId: number; messageId: number } | undefined
        if (p) this.emit({ type: 'MessageDeleted', ...p })
        break
      }
      case 'MessagePinned': {
        const p = args[0] as { projectId: number; channelId: number; messageId: number; pinned: boolean } | undefined
        if (p) this.emit({ type: 'MessagePinned', ...p })
        break
      }
      case 'MessageReactionsUpdated': {
        const p = args[0] as {
          projectId: number
          channelId: number
          messageId: number
          reactions: { emoji: string; userIds: string[] }[]
        } | undefined
        if (p) this.emit({ type: 'MessageReactionsUpdated', ...p })
        break
      }
      case 'TypingChanged': {
        const p = args[0] as { projectId: number; channelId: number; userId: string; isTyping: boolean } | undefined
        if (p) this.emit({ type: 'TypingChanged', ...p })
        break
      }
      case 'ReadStateUpdated': {
        const p = args[0] as { projectId: number; channelId: number; lastReadAt: string } | undefined
        if (p) this.emit({ type: 'ReadStateUpdated', ...p })
        break
      }
      case 'ProjectMuteUpdated': {
        const p = args[0] as { projectId: number; muted: boolean } | undefined
        if (p) this.emit({ type: 'ProjectMuteUpdated', ...p })
        break
      }
      case 'ProjectUpdated': {
        const p = args[0] as { projectId: number } | undefined
        if (p) this.emit({ type: 'ProjectUpdated', ...p })
        break
      }
      case 'CalendarUpdated': {
        const p = args[0] as { eventId: number } | undefined
        if (p) this.emit({ type: 'CalendarUpdated', ...p })
        break
      }
      case 'UserProfileUpdated': {
        const p = args[0] as {
          userId?: string
          username?: string
          jobTitle?: string
          avatarUrl?: string | null
        } | undefined
        if (p?.userId && p.username) {
          this.emit({
            type: 'UserProfileUpdated',
            userId: p.userId,
            username: p.username,
            jobTitle: p.jobTitle,
            avatarUrl: p.avatarUrl,
          })
        }
        break
      }
      case 'UserPreferencesUpdated': {
        const p = args[0] as {
          theme?: 'dark' | 'light'
          accent?: string
          notifications?: { taskReminders?: boolean; mentions?: boolean }
        } | undefined
        if (p?.theme && p.accent && p.notifications) {
          this.emit({
            type: 'UserPreferencesUpdated',
            theme: p.theme,
            accent: p.accent,
            notifications: {
              taskReminders: !!p.notifications.taskReminders,
              mentions: !!p.notifications.mentions,
            },
          })
        }
        break
      }
      case 'NotificationCreated':
        if (args[0]) this.emit({ type: 'NotificationCreated', notification: args[0] as NotificationDto })
        break
      case 'NotificationsRead': {
        const p = args[0] as { notificationId?: number; all?: boolean } | undefined
        if (p) this.emit({ type: 'NotificationsRead', notificationId: p.notificationId, all: !!p.all })
        break
      }
      case 'TasksUpdated': {
        const p = args[0] as { projectId?: number } | undefined
        if (p?.projectId != null) this.emit({ type: 'TasksUpdated', projectId: p.projectId })
        break
      }
    }
  }
}

export const chatRealtime = new ChatRealtimeClient()
