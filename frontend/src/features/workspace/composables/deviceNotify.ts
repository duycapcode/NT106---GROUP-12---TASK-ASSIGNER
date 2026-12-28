import { ref } from 'vue'
import type { AppNotification } from '../types'

/**
 * Hiện thông báo công việc ở hệ điều hành. Trong app desktop thì nhờ tiến trình chính của Electron
 * (window.taskflowNotify, xem desktop/preload.js); trên trình duyệt thì dùng Notification của web.
 */
interface DesktopNotify {
  /** true khi hệ điều hành đã nhận thông báo. */
  show(n: { id: string; title: string; body: string }): Promise<boolean>
  onClick(fn: (id: string) => void): void
}

declare global {
  interface Window {
    taskflowNotify?: DesktopNotify
  }
}

/** null: thông báo gộp nhiều việc, không trỏ tới việc nào. */
type ClickHandler = (item: AppNotification | null) => void

const ENABLED_KEY = 'taskflow:device-notify'
const SEEN_KEY = 'taskflow:device-notify-seen'
const MAX_SEEN = 300
const MAX_AGE_MS = 24 * 3600_000
/** Nhiều hơn số này cùng lúc thì gộp thành một, tránh phủ kín góc màn hình. */
const MAX_SEPARATE = 3
const GROUP_ID = 'nhieu-viec'

const desktop = window.taskflowNotify
const clickable = new Map<string, AppNotification>()
let handler: ClickHandler | null = null

function read(key: string): string | null {
  try {
    return localStorage.getItem(key)
  } catch {
    return null
  }
}

function write(key: string, value: string): void {
  try {
    localStorage.setItem(key, value)
  } catch {
    // Không lưu được thì chỉ mất tác dụng ghi nhớ
  }
}

function readSeen(): string[] {
  try {
    const list = JSON.parse(read(SEEN_KEY) ?? '[]')
    return Array.isArray(list) ? list.map(String) : []
  } catch {
    return []
  }
}

const allowed = (): boolean =>
  !!desktop || (typeof Notification !== 'undefined' && Notification.permission === 'granted')

export const deviceNotifySupported = !!desktop || typeof Notification !== 'undefined'

/** App desktop bật sẵn; trình duyệt phải được người dùng cho phép trước. */
export const deviceNotifyOn = ref(allowed() && (read(ENABLED_KEY) ?? (desktop ? 'on' : 'off')) === 'on')

/** Trả về trạng thái thực: bật trên trình duyệt có thể bị từ chối quyền. */
export async function setDeviceNotify(on: boolean): Promise<boolean> {
  if (on && !desktop && deviceNotifySupported) await Notification.requestPermission()
  deviceNotifyOn.value = on && allowed()
  write(ENABLED_KEY, deviceNotifyOn.value ? 'on' : 'off')
  return deviceNotifyOn.value
}

function onClick(id: string): void {
  handler?.(clickable.get(id) ?? null)
}
desktop?.onClick(onClick)

export function onDeviceNotifyClick(fn: ClickHandler | null): void {
  handler = fn
}

async function show(id: string, title: string, body: string): Promise<boolean> {
  try {
    if (desktop) return await desktop.show({ id, title, body })
    const n = new Notification(title, { body, tag: `taskflow-${id}` })
    n.onclick = () => {
      window.focus()
      onClick(id)
    }
    return true
  } catch {
    return false
  }
}

const isTask = (n: AppNotification) => !!n.taskId || n.kind === 'task' || n.kind === 'due_reminder'

/** Hiện những thông báo công việc mới chưa từng báo trên máy này. */
export function announce(items: AppNotification[]): void {
  const seen = readSeen()
  const known = new Set(seen)
  const fresh = items.filter(
    (n) => isTask(n) && !n.read && !known.has(n.id) && Date.now() - Date.parse(n.at) < MAX_AGE_MS,
  )
  if (!fresh.length) return
  // Ghi nhớ cả khi đang tắt, để lúc bật lại không dội ra loạt thông báo cũ
  write(SEEN_KEY, JSON.stringify([...seen, ...fresh.map((n) => n.id)].slice(-MAX_SEEN)))
  if (!deviceNotifyOn.value) return

  if (fresh.length > MAX_SEPARATE) {
    const lines = fresh.slice(0, MAX_SEPARATE).map((n) => `• ${n.body || n.title}`)
    void show(GROUP_ID, `Bạn có ${fresh.length} thông báo công việc mới`, lines.join('\n'))
    return
  }
  for (const n of fresh) {
    clickable.set(n.id, n)
    void show(n.id, n.title, [n.body, n.projectName].filter(Boolean).join('\n'))
  }
}

export function testDeviceNotify(): Promise<boolean> {
  return show('thu', 'TaskFlow', 'Thông báo công việc sẽ hiện ở đây.')
}
