import { ref, shallowRef, watch } from 'vue'
import { useProfile } from '../composables/useProfile'
import { useTasks } from '../tasks/taskStore'
import { QUICK_LABELS, buildContext, daysToSunday, greet, needsTeam, quickAnswer, toRef, type QuickKind, type TaskRef } from './assistantBrain'
import { useGroups } from '../groups/useGroups'
import { factAnswer } from './assistantFacts'
import { checkAnswer, retryNote, unsureText } from './answerCheck'
import { shortDate } from '../tasks/taskFormat'
import { taskLabel } from '../tasks/taskNames'
import { STATUS_LABELS } from '../data/constants'
import { todayISO } from '../utils/format'
import type { AiStage } from './aiProgress'
import { PRIORITY_TEXT, STATUS_TEXT, dueText, fold, hasSeveral, looksLikeCommand, parseCommand, unwrap, type CommandContext, type CreateCommand, type TaskChanges, type TaskCommand } from './assistantActions'
import type { Task } from '../types'
import { agreement, amendCreate, askedIfDone, isCancel, pointsAt, saysDeleteIt, saysDone } from './assistantDialog'
import { describeAssistantError, runAiCommand, streamChat, type ChatTurn } from './assistantService'

/* =============================================================
 * Trạng thái cuộc trò chuyện với trợ lý. Đặt ở module nên chuyển trang
 * vẫn giữ nguyên; lưu thêm vào sessionStorage (theo người dùng) để tải lại trang không mất.
 * ============================================================= */

export interface AssistantMessage {
  id: number
  role: 'user' | 'bot'
  text: string
  /** Danh sách việc bấm được (câu trả lời nhanh) */
  tasks?: TaskRef[]
  /** greeting/quick: do code tạo; ai: do AI viết; error: báo lỗi (không gửi lại cho AI) */
  kind: 'greeting' | 'quick' | 'ai' | 'error' | 'user' | 'action'
  streaming?: boolean
  /** Câu trả lời của AI chưa soát xong với dữ liệu: hiện mờ kèm "Đang soát…" */
  checking?: boolean
  /** Lúc AI đang trả lời: đang làm bước nào (xem aiProgress.ts), bắt đầu lúc nào, và câu báo bước đọc dữ liệu */
  stage?: AiStage
  since?: number
  reading?: string
  /** Lệnh tạo/sửa/xoá việc chờ người dùng xác nhận trên thẻ (xem assistantActions.ts) */
  action?: AssistantAction
  /** Trợ lý vừa hỏi tên việc: câu sau của người dùng là tên, ghép với phần đã đọc được */
  asksTitle?: CreateCommand
  /** Trợ lý vừa nói về việc này */
  about?: string
}

export interface AssistantAction {
  command: TaskCommand
  state: 'pending' | 'running' | 'done' | 'cancelled' | 'error'
  /** Kết quả hoặc lỗi sau khi chạy */
  note?: string
  /** Người dùng đã bảo tạo nhưng còn thiếu nhóm: có nhóm là chạy luôn */
  agreed?: boolean
  /** Việc vừa tạo / sửa xong, để hiểu các câu nói tiếp về nó */
  taskId?: string
  /** Các thẻ sinh ra từ cùng một câu (nhờ nhiều việc): "làm đi" / "thôi" áp dụng cho cả nhóm thẻ */
  batch?: number
}

/** Số tin gần nhất gửi kèm cho AI để nó hiểu ngữ cảnh (model nhỏ đọc prompt dài rất chậm). */
export const HISTORY_TURNS = 6

const messages = ref<AssistantMessage[]>([])
const busy = ref(false)
const open = ref(false)
const controller = shallowRef<AbortController | null>(null)
let seq = 0
let loadedFor = ''

const storageKey = (uid: string) => `taskflow:assistant:${uid}`

function load(uid: string): void {
  if (loadedFor === uid) return
  loadedFor = uid
  try {
    const saved = JSON.parse(sessionStorage.getItem(storageKey(uid)) ?? '[]') as AssistantMessage[]
    messages.value = Array.isArray(saved)
      ? saved.map((m) => ({
          ...m,
          streaming: false,
          checking: false,
          // Tải lại trang giữa lúc đang chạy lệnh: không biết đã xong chưa, cho bấm lại (máy chủ chặn trùng phiên bản)
          action: m.action?.state === 'running' ? { ...m.action, state: 'pending' } : m.action,
        }))
      : []
  } catch {
    messages.value = []
  }
  seq = messages.value.reduce((m, x) => Math.max(m, x.id), 0)
}

function persist(): void {
  if (!loadedFor) return
  try {
    sessionStorage.setItem(storageKey(loadedFor), JSON.stringify(messages.value.slice(-60)))
  } catch {
    /* bị chặn hoặc đầy: chỉ giữ trong bộ nhớ */
  }
}

watch(messages, persist, { deep: true })

function push(m: Omit<AssistantMessage, 'id'>): AssistantMessage {
  messages.value.push({ ...m, id: ++seq })
  return messages.value[messages.value.length - 1]
}

/** Câu gõ tay trùng một câu hỏi nhanh thì trả lời bằng code luôn, khỏi chờ AI. */
const normalize = (s: string) =>
  s.toLowerCase().replace(/[^\p{L}\p{N}]+/gu, ' ').trim()

export function matchQuick(question: string): QuickKind | null {
  const q = normalize(question)
  const hit = (Object.keys(QUICK_LABELS) as QuickKind[]).find((k) => normalize(QUICK_LABELS[k]) === q)
  return hit ?? null
}

/** Hiện thay cho câu trả lời đầu khi nó không khớp dữ liệu, trong lúc chờ AI trả lời lại */
export const RETRYING = 'Câu trả lời vừa rồi có chỗ chưa khớp dữ liệu, mình đang trả lời lại…'


/** Tin nhắn để gửi cho AI: bỏ lời chào và tin lỗi, chỉ lấy vài lượt gần nhất. */
export function toTurns(list: AssistantMessage[]): ChatTurn[] {
  const turns = list
    .filter((m) => m.kind !== 'greeting' && m.kind !== 'error' && m.text.trim())
    .map<ChatTurn>((m) => ({
      role: m.role === 'user' ? 'user' : 'assistant',
      // Câu trả lời nhanh có danh sách việc: gửi kèm mã để AI hiểu đang nói việc nào
      content: (m.text + (m.tasks?.length ? '\n' + m.tasks.map((t) => `${t.code} ${t.title}`).join('\n') : '')).slice(0, 2000),
    }))
    .slice(-HISTORY_TURNS)
  // Lượt đầu gửi đi phải là của người dùng
  while (turns.length && turns[0].role !== 'user') turns.shift()
  return turns
}

/** Công việc chỉ có hạn chót, nên khoảng thời gian ghi thành một dòng trong mô tả */
const periodText = (start: string, due: string) => `Thời gian: từ ${dueText(start)}${due ? ` đến ${dueText(due)}` : ''}`
const withPeriod = (description: string | undefined, line: string) =>
  [line, ...(description ?? '').split('\n').filter((l) => !/^Thời gian: từ /.test(l))].join('\n').trim()

export function useAssistant() {
  const store = useTasks()
  const { user, profile, firstName } = useProfile()

  const groups = useGroups()
  load(user.value?.id ?? 'guest')

  const nameOf = (id: string) => groups.person(id).name
  /** Những người có việc trong danh sách, để nhận ra tên trong câu hỏi ("Huy đang làm gì?") */
  const peopleInTasks = () =>
    [...new Set(store.tasks.value.map((t) => t.assigneeId).filter((x): x is string => !!x))].map((id) => ({ id, name: nameOf(id) }))
  /** Soát câu trả lời của AI với dữ liệu thật: mã việc, hạn, người làm/duyệt (xem answerCheck.ts) */
  const verify = (question: string, answer: string) =>
    checkAnswer({
      question,
      answer,
      tasks: store.tasks.value.map((t) => ({
        code: t.key,
        title: t.title,
        due: shortDate(t.due),
        status: STATUS_LABELS[t.status],
        assignee: t.assigneeId ? nameOf(t.assigneeId) : null,
        reviewer: t.reviewerId ? nameOf(t.reviewerId) : null,
      })),
      // Không gồm chính người dùng: AI gọi họ là "bạn", tên họ có thể trùng đại từ
      people: peopleInTasks().filter((p) => p.id !== store.meId.value).map((p) => p.name),
      today: shortDate(todayISO()),
      toSunday: daysToSunday(todayISO()),
    })
  /** Người có thể nhận việc: thành viên các nhóm mình ở, cộng những người đang có việc */
  const assignable = () => {
    const ids = new Set<string>([store.meId.value, ...peopleInTasks().map((p) => p.id)])
    for (const g of groups.groups.value) for (const m of g.members) ids.add(m.userId)
    return [...ids].map((id) => ({
      id,
      name: nameOf(id),
      // Biệt danh trong từng nhóm: người dùng có thể gọi bằng tên nào cũng được
      aliases: groups.groups.value.filter((g) => g.members.some((m) => m.userId === id)).map((g) => groups.displayName(g.id, id)),
    })).filter((p) => p.name.trim())
  }

  /** Không nói nhóm nào: chọn sẵn nhóm của việc gần nhất của mình (vẫn đổi được trên thẻ). */
  function withProject(c: TaskCommand): TaskCommand {
    if (c.kind !== 'create' || c.projectId) return c
    const recent = store.tasks.value.filter((t) => t.assigneeId === store.meId.value).sort((x, y) => y.key - x.key)
    return { ...c, projectId: recent.find((t) => store.projects.some((p) => p.id === t.projectId))?.projectId ?? null }
  }

  function pushAction(command: TaskCommand, note?: string, lead = ''): AssistantMessage {
    const c = withProject(command)
    // Nhắn lại cùng một việc: thẻ mới thay thẻ cũ, khỏi bấm nhầm thành hai việc
    if (c.kind === 'create')
      for (const m of messages.value)
        if (isWaiting(m) && m.action?.command.kind === 'create' && fold(m.action.command.title) === fold(c.title))
          m.action = { ...m.action, state: 'cancelled', note: 'Đã thay bằng thẻ mới bên dưới.' }
    return push({ role: 'bot', kind: 'action', text: lead + describe(c), action: { command: c, state: 'pending', note } })
  }

  const say = (text: string, extra: Partial<AssistantMessage> = {}) => push({ role: 'bot', kind: 'quick', text, ...extra })
  const lastBot = () => [...messages.value].reverse().find((m) => m.role === 'bot')
  const isWaiting = (m: AssistantMessage) => m.action?.state === 'pending' || m.action?.state === 'error'
  /** Thẻ mới nhất trong vài lượt gần đây, nếu còn chờ. Không lùi về thẻ cũ hơn: "thôi" rồi "tạo đi" không được chạy thẻ khác */
  const pendingCard = () => {
    const card = [...messages.value.slice(-12)].reverse().find((m) => m.action)
    if (!card || isWaiting(card)) return card
    return card.action?.state === 'done' ? batchOf(card).filter(isWaiting).pop() : undefined
  }
  const batchOf = (card: AssistantMessage) =>
    card.action?.batch === undefined ? [card] : messages.value.filter((m) => m.action?.batch === card.action?.batch)

  async function runPending(id: number): Promise<void> {
    const m = messages.value.find((x) => x.id === id)!
    const c = m.action!.command
    if (c.kind === 'delete') {
      say('Xoá thì không lấy lại được, nên bạn bấm nút Xoá trên thẻ giúp mình nhé.')
      return
    }
    if (c.kind === 'create' && !c.projectId) {
      m.action = { ...m.action!, agreed: true }
      say(`Tạo trong nhóm nào: ${store.projects.map((p) => p.name).join(', ')}?`)
      return
    }
    await confirmAction(id, c)
    say(m.action?.note ?? m.text)
  }

  /** Câu nối tiếp thẻ đang chờ hoặc câu trợ lý vừa hỏi. true: đã trả lời xong. */
  async function followUp(q: string, ctx: CommandContext): Promise<boolean> {
    const pending = pendingCard()
    const latest = lastBot()
    const user = () => push({ role: 'user', kind: 'user', text: q })

    const topic = askedIfDone(q)
    if (topic !== null) return answerIfDone(user, topic, pending)

    const yes = agreement(q)
    if (yes === 'explicit' || (yes === 'bare' && pending && latest === pending)) {
      user()
      if (pending) for (const m of batchOf(pending).filter(isWaiting)) await runPending(m.id)
      else say('Bạn muốn tạo việc gì? Nhắn tên việc, kèm hạn nếu có, ví dụ "ôn thi hạn thứ 7".', { asksTitle: emptyDraft() })
      return true
    }
    if (isCancel(q) && (pending || latest?.asksTitle)) {
      user()
      if (pending) batchOf(pending).filter(isWaiting).forEach((m) => cancelAction(m.id))
      say('Đã huỷ, mình chưa thay đổi gì.')
      return true
    }
    // Thẻ sửa đang chờ: "giao cho t", "hạn CN" thêm vào thẻ đó
    const editing = pending?.action?.command
    const edited = editing?.kind === 'update' ? store.taskById(editing.taskId) : undefined
    if (pending && editing?.kind === 'update' && edited && !parseCommand(q, ctx)) {
      const { status, ...ch } = editing.changes
      const next = amendCreate(q, { ...asDraft(edited), ...ch }, ctx)
      if (next) {
        user()
        if (pending.action) pending.action = { ...pending.action, state: 'cancelled', note: 'Đã thay bằng thẻ mới bên dưới.' }
        pushChanges(edited, next.command, next.note, status)
        return true
      }
    }
    // Nói tiếp về việc vừa tạo / vừa nhắc tới: "thời gian từ hôm nay tới chủ nhật", "giao cho Huy", "ôn thi đó"
    const focus = pending ? undefined : focusTask()
    if (!pending && !latest?.asksTitle) {
      const name = /\?\s*$/.test(q) ? null : pointsAt(q)
      const named = name ? store.tasks.value.filter((t) => fold(t.title).trim() === name) : []
      const target = name === '' ? focus : (named.find((t) => t.id === focus?.id) ?? (named.length === 1 ? named[0] : undefined))
      if (target) {
        user()
        const who = target.assigneeId ? `giao cho ${nameOf(target.assigneeId)}` : 'chưa giao cho ai'
        say(`${taskLabel(target)}: ${STATUS_LABELS[target.status].toLowerCase()}, hạn ${dueText(target.due)}, ${who}. Bạn muốn đổi gì: hạn, người làm, ưu tiên hay trạng thái?`, { about: target.id })
        return true
      }
      if (focus && saysDeleteIt(q)) {
        user()
        pushAction({ kind: 'delete', taskIds: [focus.id] })
        return true
      }
      if (focus && saysDone(q)) {
        user()
        pushAction({ kind: 'update', taskId: focus.id, changes: { status: 'done' } })
        return true
      }
      if (!parseCommand(q, ctx)) {
        const base = focus ? asDraft(focus) : emptyDraft()
        const next = amendCreate(q, base, ctx)
        if (next && focus) {
          user()
          pushChanges(focus, next.command, next.note)
          return true
        }
        // Có khoảng thời gian mà chưa biết của việc nào: hỏi tên, giữ lại ngày đã nói
        if (next?.command.start) {
          user()
          say(`Từ ${dueText(next.command.start)} đến ${dueText(next.command.due)} là cho việc nào? Nhắn tên việc giúp mình.`, { asksTitle: next.command })
          return true
        }
      }
    }
    if (latest?.asksTitle && !parseCommand(q, ctx) && !/\?\s*$/.test(q)) {
      const draft = latest.asksTitle
      const same = store.tasks.value.filter((t) => fold(t.title).trim() === pointsAt(q))
      if (same.length === 1 && (draft.due || draft.start)) {
        user()
        pushChanges(same[0], { ...asDraft(same[0]), due: draft.due || same[0].due, ...(draft.start && { start: draft.start }) })
        return true
      }
      const r = parseCommand(`tạo việc ${unwrap(q)}`, ctx)
      if (r?.ok && r.command.kind === 'create') {
        user()
        const c = r.command
        pushAction({ ...c, start: c.start ?? draft.start, due: c.due || draft.due, projectId: c.projectId ?? draft.projectId,
          priority: c.priority === 'medium' ? draft.priority : c.priority,
          assigneeId: c.assigneeId === ctx.me ? draft.assigneeId : c.assigneeId }, r.note)
        return true
      }
    }
    if (pending?.action?.command.kind === 'create' && !parseCommand(q, ctx)) {
      const next = amendCreate(q, pending.action.command, ctx)
      if (next) {
        const agreed = pending.action.agreed
        user()
        // Thẻ cũ đóng lại, thẻ mới hiện ngay dưới câu vừa nhắn
        pending.action = { ...pending.action, state: 'cancelled', note: 'Đã sửa, xem thẻ mới bên dưới.' }
        const card = pushAction(next.command, next.note)
        if (pending.action.batch !== undefined) card.action = { ...card.action!, batch: pending.action.batch }
        if (agreed && !next.note) await runPending(card.id)
        return true
      }
    }
    return false
  }

  /** Việc đang được nói tới trong vài lượt gần đây */
  function focusTask() {
    for (const m of [...messages.value.slice(-12)].reverse()) {
      const c = m.action?.command
      const t = store.taskById(m.about ?? m.action?.taskId ?? (c?.kind === 'update' ? c.taskId : ''))
      if (t) return t
      if (m.action) return undefined
    }
    return undefined
  }

  const asDraft = (t: Task): CreateCommand => ({
    kind: 'create', title: t.title, projectId: t.projectId, due: t.due, priority: t.priority, assigneeId: t.assigneeId,
  })

  /** Thẻ sửa việc, chỉ gồm những gì khác hiện tại */
  function pushChanges(t: Task, to: CreateCommand, note?: string, status?: TaskChanges['status']): void {
    const changes: TaskChanges = status ? { status } : {}
    if (to.title !== t.title) changes.title = to.title
    if (to.due !== t.due) changes.due = to.due
    if (to.priority !== t.priority) changes.priority = to.priority
    if (to.assigneeId !== t.assigneeId && !note) changes.assigneeId = to.assigneeId
    if (to.start && !t.description?.includes(periodText(to.start, to.due))) changes.start = to.start
    if (Object.keys(changes).length) pushAction({ kind: 'update', taskId: t.id, changes }, note)
    else say(note ?? `${taskLabel(t)} đã đúng như vậy rồi, không cần đổi gì.`, { about: t.id })
  }

  const emptyDraft = (): CreateCommand => ({
    kind: 'create', title: '', projectId: store.projects.length === 1 ? store.projects[0].id : null, due: '', priority: 'medium', assigneeId: store.meId.value,
  })

  /** "thêm lịch ôn thi chưa": trả lời theo thẻ và danh sách việc thật, không để AI đoán. */
  function answerIfDone(user: () => void, topic: string, pending?: AssistantMessage): boolean {
    const key = fold(topic).trim()
    const about = (title: string) => !key || fold(title).includes(key) || key.includes(fold(title).trim())
    const p = pending?.action?.command
    const done = [...messages.value].reverse().find((m) => m.action?.state === 'done' && m.action.command.kind === 'create')
    if (p?.kind === 'create' && about(p.title)) {
      user()
      say(`Chưa. "${p.title}" còn chờ bạn đồng ý: nhắn "tạo đi" hoặc bấm Xác nhận trên thẻ.`)
      return true
    }
    if (!key && !done) return false
    user()
    const found = key ? store.tasks.value.filter((t) => fold(t.title).includes(key)) : []
    if (found.length) say(`Rồi, có ${found.length} việc như vậy:`, { tasks: found.slice(0, 8).map(toRef) })
    else if (done?.action?.command.kind === 'create' && about(done.action.command.title)) say(`Rồi. ${done.text}`)
    else pushAction({ ...emptyDraft(), title: topic[0].toUpperCase() + topic.slice(1) }, undefined, `Chưa có việc nào tên "${topic}". Mình soạn sẵn, bạn xem rồi xác nhận nhé: `)
    return true
  }

  /** Người dùng sửa tay trên thẻ */
  function editAction(id: number, command: TaskCommand): void {
    const m = messages.value.find((x) => x.id === id)
    if (m?.action && (m.action.state === 'pending' || m.action.state === 'error')) m.action = { ...m.action, command }
  }

  /** Câu mô tả lệnh (hiện trên thẻ và gửi cho AI làm ngữ cảnh cuộc trò chuyện) */
  function describe(c: TaskCommand): string {
    const code = (id: string) => {
      const t = store.taskById(id)
      return t ? taskLabel(t) : 'việc đã xoá'
    }
    if (c.kind === 'delete') return `Xoá ${c.taskIds.length} công việc: ${c.taskIds.map(code).join(', ')}.`
    if (c.kind === 'create') {
      const project = store.projects.find((p) => p.id === c.projectId)?.name ?? 'chưa chọn nhóm'
      return `Tạo công việc "${c.title}" trong nhóm ${project}, ${c.start ? `từ ${dueText(c.start)} đến` : 'hạn'} ${dueText(c.due)}, ưu tiên ${PRIORITY_TEXT[c.priority].toLowerCase()}, giao cho ${c.assigneeId ? nameOf(c.assigneeId) : 'chưa ai'}.`
    }
    const ch = c.changes
    const parts = [
      ch.title !== undefined && `đổi tên thành "${ch.title}"`,
      ch.start !== undefined && `ghi thời gian bắt đầu ${dueText(ch.start)}`,
      ch.due !== undefined && `đổi hạn sang ${dueText(ch.due)}`,
      ch.assigneeId !== undefined && (ch.assigneeId ? `giao cho ${nameOf(ch.assigneeId)}` : 'bỏ người làm'),
      ch.priority !== undefined && `ưu tiên ${PRIORITY_TEXT[ch.priority].toLowerCase()}`,
      ch.status !== undefined && `chuyển sang "${STATUS_TEXT[ch.status]}"`,
    ].filter(Boolean)
    return `Sửa ${code(c.taskId)}: ${parts.join(', ')}.`
  }

  /** Chạy lệnh người dùng đã xác nhận (có thể đã sửa trên thẻ). Máy chủ vẫn kiểm tra quyền như khi làm tay. */
  async function confirmAction(id: number, command: TaskCommand): Promise<void> {
    const m = messages.value.find((x) => x.id === id)
    if (!m?.action || m.action.state === 'running' || m.action.state === 'done') return
    const batch = m.action.batch
    m.action = { command, state: 'running', batch }
    let note = ''
    let taskId: string | undefined
    let ok = false
    if (command.kind === 'create') {
      if (!command.projectId) note = 'Hãy chọn nhóm cho công việc.'
      else {
        const r = await store.submitTask({
          title: command.title,
          projectId: command.projectId,
          due: command.due || undefined,
          priority: command.priority,
          assigneeId: command.assigneeId,
          description: command.start ? periodText(command.start, command.due) : undefined,
        })
        ok = r.ok
        if (r.ok) taskId = r.value.id
        note = r.ok ? `Đã tạo việc ${taskLabel(r.value)}.` : r.error
      }
    } else if (command.kind === 'update') {
      const { status, start, ...rest } = command.changes
      const t = store.taskById(command.taskId)
      const patch = start && t ? { ...rest, description: withPeriod(t.description, periodText(start, rest.due ?? t.due)) } : rest
      const r = await store.updateTaskRemote(command.taskId, status ? { ...patch, status } : patch)
      ok = r.ok
      taskId = command.taskId
      note = r.ok ? `Đã cập nhật ${taskLabel(r.value)}.` : r.error
    } else {
      // Xoá từng việc: máy chủ cho người tạo tự xoá việc của mình, còn xoá hàng loạt cần quyền xoá của nhóm
      const failed: string[] = []
      let done = 0
      let error = ''
      for (const id of command.taskIds) {
        const t = store.taskById(id)
        const r = await store.deleteTasksRemote([id])
        if (r.ok) done += r.value
        else {
          failed.push(t ? taskLabel(t) : 'một việc')
          error = r.error
        }
      }
      ok = failed.length === 0
      note = ok
        ? `Đã xoá ${done} công việc.`
        : `${done ? `Đã xoá ${done} việc; ` : ''}chưa xoá được ${failed.join(', ')} (${error}).`
      // Xoá được một phần: thẻ chỉ giữ các việc còn lại để bấm lại
      if (done && !ok) command = { kind: 'delete', taskIds: command.taskIds.filter((x) => !!store.taskById(x)) }
    }
    m.action = { command, state: ok ? 'done' : 'error', note, taskId: ok ? taskId : undefined, batch }
    m.text = ok ? note : `${describe(command)} Chưa làm được: ${note}`
  }

  function cancelAction(id: number): void {
    const m = messages.value.find((x) => x.id === id)
    if (!m?.action || m.action.state === 'running' || m.action.state === 'done') return
    m.action = { ...m.action, state: 'cancelled' }
    m.text = 'Đã huỷ, mình chưa thay đổi gì.'
  }

  const contextFor = (includeTeam: boolean) =>
    buildContext(store.tasks.value, store.projects, store.meId.value, { includeTeam, nameOf })

  const greeting = () => greet(store.tasks.value, store.meId.value, firstName.value)

  function ensureGreeting(): void {
    if (!messages.value.length) push({ role: 'bot', kind: 'greeting', text: greeting().text })
  }

  function askQuick(kind: QuickKind): void {
    push({ role: 'user', kind: 'user', text: QUICK_LABELS[kind] })
    const r = quickAnswer(kind, store.tasks.value, store.meId.value)
    push({ role: 'bot', kind: 'quick', text: r.text, tasks: r.tasks })
  }

  async function askAi(question: string): Promise<void> {
    const q = question.trim().slice(0, 1500)
    if (!q || busy.value) return
    const quick = matchQuick(q)
    if (quick) return askQuick(quick)
    // Lệnh tạo/sửa/xoá việc: code đọc lệnh, hiện thẻ cho người dùng xác nhận, chưa làm gì cho tới khi bấm
    const ctx: CommandContext = {
      tasks: store.tasks.value, projects: store.projects, me: store.meId.value, people: assignable(), today: todayISO(),
    }
    if (await followUp(q, ctx)) return
    // Một câu nhờ nhiều việc: code chỉ đọc được một lệnh, để AI tách đủ
    const several = store.remoteTasks.value && hasSeveral(q, ctx)
    const cmd = several ? null : parseCommand(q, ctx)
    // Thiếu tên việc ("tạo việc mới hạn mai") hoặc câu viết tự do: nhờ AI chọn công cụ (function calling) trên máy chủ
    const tryAi = store.remoteTasks.value && (cmd ? !cmd.ok && !!cmd.needsTitle : several || looksLikeCommand(q))
    if (cmd && !tryAi) {
      push({ role: 'user', kind: 'user', text: q })
      if (cmd.ok) pushAction(cmd.command, cmd.note)
      else say(cmd.reply, { asksTitle: cmd.draft })
      return
    }
    let userPushed = false
    if (tryAi) {
      userPushed = true
      if (await askCommandAi(q, cmd && !cmd.ok ? cmd.draft : undefined)) return
    }
    // Hỏi dữ kiện (hạn, ai làm, đếm, danh sách): trả lời bằng code từ dữ liệu thật, không để AI đoán
    const fact = factAnswer({
      question: q, tasks: store.tasks.value, projects: store.projects, me: store.meId.value, nameOf, people: peopleInTasks(),
    })
    if (fact) {
      if (!userPushed) push({ role: 'user', kind: 'user', text: q })
      push({ role: 'bot', kind: 'quick', text: fact.text, tasks: fact.tasks })
      return
    }
    if (!userPushed) push({ role: 'user', kind: 'user', text: q })
    const turns = toTurns(messages.value)
    // Chỉ gửi việc của người khác khi câu hỏi (hoặc câu hỏi ngay trước) nhắc tới nhóm
    const recentAsks = turns.filter((t) => t.role === 'user').slice(-2).map((t) => t.content).join('\n')
    const includeTeam = needsTeam(recentAsks, store.tasks.value, store.meId.value)
    const sent = store.tasks.value.filter(
      (t) => t.status !== 'done' && (includeTeam || t.assigneeId === store.meId.value || t.reviewerId === store.meId.value),
    ).length
    const reply = push({
      role: 'bot', kind: 'ai', text: '', streaming: true, checking: true,
      stage: 'reading', since: Date.now(),
      reading: sent ? `Đang đọc ${sent} công việc${includeTeam ? ' của nhóm' : ' của bạn'}…` : 'Đang đọc câu hỏi…',
    })

    busy.value = true
    const ac = new AbortController()
    controller.value = ac
    // replaceFirst: chữ đầu tiên của lần trả lời mới thay cho dòng báo "đang trả lời lại"
    const run = (history: ChatTurn[], replaceFirst = false) =>
      streamChat({
        messages: history,
        context: contextFor(includeTeam),
        userName: profile.value.displayName,
        signal: ac.signal,
        onChunk: (t) => {
          if (replaceFirst) {
            reply.text = ''
            replaceFirst = false
          }
          if (reply.stage === 'reading' || reply.stage === 'retrying') reply.stage = 'writing'
          reply.text += t
        },
      })
    try {
      await run(turns)
      reply.stage = 'checking'
      // Có chỗ không khớp dữ liệu: hỏi lại một lần, chỉ rõ chỗ sai; vẫn sai thì không hiện câu bịa
      let issues = reply.text.trim() ? verify(q, reply.text) : []
      if (issues.length) {
        const first = reply.text
        reply.text = RETRYING
        reply.stage = 'retrying'
        await run([...turns, { role: 'assistant', content: first }, { role: 'user', content: retryNote(issues) }], true)
        if (reply.text === RETRYING) reply.text = ''
        issues = reply.text.trim() ? verify(q, reply.text) : []
        if (issues.length) reply.text = unsureText()
      }
      // Model nhỏ hay chép mã mẫu "(ví dụ: TF-XXX)"
      reply.text = reply.text.replace(/\s*\((?:ví dụ|vd)[^()]*TF-[Xx…]+[^()]*\)|\s*\bTF-[Xx…]+/giu, '')
      if (!reply.text.trim()) {
        reply.kind = 'error'
        reply.text = 'AI không trả lời gì. Hãy hỏi lại theo cách khác.'
      }
    } catch (e) {
      if (e instanceof DOMException && e.name === 'AbortError') {
        reply.text = reply.text.trim() ? `${reply.text} …(đã dừng)` : 'Đã dừng.'
        if (reply.text === 'Đã dừng.') reply.kind = 'error'
      } else {
        reply.kind = 'error'
        reply.text = describeAssistantError(e)
      }
    } finally {
      reply.checking = false
      reply.streaming = false
      reply.stage = undefined
      busy.value = false
      controller.value = null
    }
  }

  /**
   * AI Function Calling: máy chủ cho model chọn công cụ rồi soát tham số. true = đã xử lý (thẻ xác nhận, hỏi lại
   * hoặc báo lỗi); false = model thấy đây không phải lệnh, để askAi trả lời như câu hỏi thường.
   */
  async function askCommandAi(q: string, draft?: CreateCommand): Promise<boolean> {
    const history = messages.value.filter((m) => m.role === 'user').slice(-3).map((m) => m.text)
    push({ role: 'user', kind: 'user', text: q })
    const reply = push({
      role: 'bot', kind: 'ai', text: '', streaming: true, stage: 'reading', since: Date.now(), reading: 'Đang hiểu yêu cầu…',
    })
    busy.value = true
    const ac = new AbortController()
    controller.value = ac
    try {
      const r = await runAiCommand(q, history, ac.signal)
      const more = r.more ?? []
      const batch = more.some((m) => m.command) ? reply.id : undefined
      const pushMore = () => {
        for (const m of more) {
          if (m.command) {
            const card = pushAction(m.command, m.note ?? undefined)
            card.action = { ...card.action!, batch }
          } else if (m.reply) say(m.reply)
        }
      }
      if (r.command) {
        reply.kind = 'action'
        const command = withProject(r.command)
        reply.text = describe(command) + (r.note ? ` ${r.note}` : '')
        reply.action = { command, state: 'pending', batch }
        pushMore()
        return true
      }
      if (r.reply) {
        reply.kind = 'quick'
        reply.text = r.reply
        if (!more.length) reply.asksTitle = draft
        pushMore()
        return true
      }
      // Không phải lệnh: bỏ tin tạm, để trợ lý trả lời như câu hỏi thường
      messages.value = messages.value.filter((m) => m.id !== reply.id)
      return false
    } catch (e) {
      // Người dùng bấm dừng (hoặc xoá cuộc trò chuyện): không phải lỗi
      reply.kind = ac.signal.aborted ? 'quick' : 'error'
      reply.text = ac.signal.aborted ? 'Đã dừng, mình chưa thay đổi gì.' : describeAssistantError(e)
      return true
    } finally {
      reply.streaming = false
      reply.stage = undefined
      busy.value = false
      if (controller.value === ac) controller.value = null
    }
  }

  function stop(): void {
    controller.value?.abort()
  }

  function clear(): void {
    stop()
    messages.value = []
    ensureGreeting()
  }

  return {
    messages, busy, open, greeting, ensureGreeting, askQuick, askAi, stop, clear,
    confirmAction, cancelAction, editAction, describe, assignable,
  }
}

/** Chỉ dùng trong test. */
export function __resetAssistant(): void {
  controller.value?.abort()
  messages.value = []
  busy.value = false
  open.value = false
  loadedFor = ''
  seq = 0
}
