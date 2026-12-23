import { ref, shallowRef, watch } from 'vue'
import { useProfile } from '../composables/useProfile'
import { useTasks } from '../tasks/taskStore'
import { QUICK_LABELS, buildContext, greet, needsTeam, quickAnswer, type QuickKind, type TaskRef } from './assistantBrain'
import { useGroups } from '../groups/useGroups'
import { factAnswer } from './assistantFacts'
import { checkAnswer, retryNote, unsureText } from './answerCheck'
import { shortDate } from '../tasks/taskFormat'
import { STATUS_LABELS } from '../data/constants'
import { todayISO } from '../utils/format'
import { describeAssistantError, streamChat, warmUp as requestWarmUp, type ChatTurn } from './assistantService'
import type { AiStage } from './aiProgress'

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
  kind: 'greeting' | 'quick' | 'ai' | 'error' | 'user'
  streaming?: boolean
  /** Câu trả lời của AI chưa soát xong với dữ liệu: hiện mờ kèm "Đang soát…" */
  checking?: boolean
  /** Lúc AI đang trả lời: đang làm bước nào (xem aiProgress.ts), bắt đầu lúc nào, và câu báo bước đọc dữ liệu */
  stage?: AiStage
  since?: number
  reading?: string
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
    messages.value = Array.isArray(saved) ? saved.map((m) => ({ ...m, streaming: false, checking: false })) : []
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

/** Nạp model lại sau mỗi khoảng này là đủ, vì backend giữ model trong RAM 30 phút. */
export const WARMUP_EVERY_MS = 5 * 60 * 1000
let lastWarmUp = 0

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
    })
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

  /** Báo backend nạp sẵn model (tối đa mỗi 5 phút một lần). */
  function warmUp(): void {
    if (!user.value || Date.now() - lastWarmUp < WARMUP_EVERY_MS) return
    lastWarmUp = Date.now()
    // Cùng dữ liệu sẽ gửi khi hỏi (thường chỉ việc của tôi) để model đọc quen trước
    void requestWarmUp(
      contextFor(false),
      profile.value.displayName,
    )
  }

  async function askAi(question: string): Promise<void> {
    const q = question.trim().slice(0, 1500)
    if (!q || busy.value) return
    const quick = matchQuick(q)
    if (quick) return askQuick(quick)
    // Hỏi dữ kiện (hạn, ai làm, đếm, danh sách): trả lời bằng code từ dữ liệu thật, không để AI đoán
    const fact = factAnswer({
      question: q, tasks: store.tasks.value, projects: store.projects, me: store.meId.value, nameOf, people: peopleInTasks(),
    })
    if (fact) {
      push({ role: 'user', kind: 'user', text: q })
      push({ role: 'bot', kind: 'quick', text: fact.text, tasks: fact.tasks })
      return
    }
    push({ role: 'user', kind: 'user', text: q })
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
    lastWarmUp = Date.now()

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
        if (issues.length) reply.text = unsureText(issues)
      }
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

  function stop(): void {
    controller.value?.abort()
  }

  function clear(): void {
    stop()
    messages.value = []
    ensureGreeting()
  }

  return { messages, busy, open, greeting, ensureGreeting, askQuick, askAi, warmUp, stop, clear }
}

/** Chỉ dùng trong test. */
export function __resetAssistant(): void {
  lastWarmUp = 0
  controller.value?.abort()
  messages.value = []
  busy.value = false
  open.value = false
  loadedFor = ''
  seq = 0
}
