import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { AppNotification } from '@/features/workspace/types'

type Notify = typeof import('@/features/workspace/composables/deviceNotify')

const shown: { id: string; title: string; body: string }[] = []
let click: (id: string) => void = () => undefined

function item(id: number, extra: Partial<AppNotification> = {}): AppNotification {
  return {
    id: String(id),
    kind: 'task',
    title: 'Bạn được giao công việc mới',
    body: 'Ôn DSA — Cần làm',
    at: new Date().toISOString(),
    read: false,
    taskId: '7',
    projectName: 'CNtest',
    ...extra,
  }
}

/** Nạp lại module để mô phỏng mở lại app; localStorage vẫn còn. */
async function load(): Promise<Notify> {
  vi.resetModules()
  return import('@/features/workspace/composables/deviceNotify')
}

function desktop(): void {
  window.taskflowNotify = {
    show: async (n) => {
      shown.push(n)
      return true
    },
    onClick: (fn) => {
      click = fn
    },
  }
}

beforeEach(() => {
  shown.length = 0
  localStorage.clear()
  desktop()
})
afterEach(() => {
  delete window.taskflowNotify
  vi.unstubAllGlobals()
})

describe('Thông báo công việc trên máy', () => {
  it('app desktop: mặc định bật, hiện tiêu đề, nội dung và tên nhóm', async () => {
    const m = await load()
    m.announce([item(1)])
    expect(shown).toEqual([{ id: '1', title: 'Bạn được giao công việc mới', body: 'Ôn DSA — Cần làm\nCNtest' }])
  })

  it('không báo lại cái đã báo, kể cả sau khi mở lại app', async () => {
    let m = await load()
    m.announce([item(1)])
    m.announce([item(1)])
    m = await load()
    m.announce([item(1), item(2)])
    expect(shown.map((s) => s.id)).toEqual(['1', '2'])
  })

  it('bỏ qua cái đã đọc, cái cũ hơn một ngày và tin không phải công việc', async () => {
    const m = await load()
    m.announce([
      item(1, { read: true }),
      item(2, { at: new Date(Date.now() - 25 * 3600_000).toISOString() }),
      item(3, { kind: 'mention', taskId: null, channelId: '4' }),
      item(4, { kind: 'calendar', taskId: null, eventId: '4' }),
    ])
    expect(shown).toEqual([])
    m.announce([item(5, { kind: 'mention' }), item(6, { kind: 'due_reminder' })])
    expect(shown.map((s) => s.id)).toEqual(['5', '6'])
  })

  it('nhiều cái cùng lúc thì gộp một, bấm vào mở danh sách thông báo', async () => {
    const m = await load()
    const opened = vi.fn()
    m.onDeviceNotifyClick(opened)
    m.announce([1, 2, 3, 4].map((id) => item(id)))
    expect(shown).toHaveLength(1)
    expect(shown[0]!.title).toBe('Bạn có 4 thông báo công việc mới')
    click(shown[0]!.id)
    expect(opened).toHaveBeenCalledWith(null)
  })

  it('bấm vào thông báo thì trả về đúng công việc', async () => {
    const m = await load()
    const opened = vi.fn()
    m.onDeviceNotifyClick(opened)
    m.announce([item(9, { taskId: '42' })])
    click('9')
    expect(opened).toHaveBeenCalledWith(expect.objectContaining({ taskId: '42' }))
  })

  it('tắt thì không hiện, bật lại không dội cái cũ, và nhớ lựa chọn', async () => {
    let m = await load()
    await m.setDeviceNotify(false)
    m = await load()
    expect(m.deviceNotifyOn.value).toBe(false)
    m.announce([item(1)])
    await m.setDeviceNotify(true)
    m.announce([item(1), item(2)])
    expect(shown.map((s) => s.id)).toEqual(['2'])
  })

  it('trình duyệt: tắt đến khi người dùng bật; bị chặn quyền thì vẫn tắt', async () => {
    delete window.taskflowNotify
    const made: string[] = []
    let answer = 'denied'
    class FakeNotification {
      static permission = 'default'
      static requestPermission = async () => (FakeNotification.permission = answer)
      onclick: (() => void) | null = null
      constructor(title: string) {
        made.push(title)
      }
    }
    vi.stubGlobal('Notification', FakeNotification)

    const m = await load()
    m.announce([item(1)])
    expect(await m.setDeviceNotify(true)).toBe(false)
    expect(m.deviceNotifyOn.value).toBe(false)
    answer = 'granted'
    expect(await m.setDeviceNotify(true)).toBe(true)
    m.announce([item(2)])
    expect(made).toEqual(['Bạn được giao công việc mới'])
  })
})
