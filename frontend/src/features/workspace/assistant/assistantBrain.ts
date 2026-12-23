import { PRIORITY_LABELS, STATUS_LABELS } from '../data/constants'
import { isDueWithin, isOpen, isOverdue } from '../composables/useInsights'
import { daysUntil, dueInfo, shortDate } from '../tasks/taskFormat'
import { repeatedTitle } from '../tasks/taskNames'
import type { Project, Task } from '../types'
import { todayISO } from '../utils/format'

/* =============================================================
 * "Não" của trợ lý: các câu trả lời nhanh tính bằng code (chính xác, tức thì)
 * và bản tóm tắt công việc gửi kèm câu hỏi cho AI. Toàn hàm thuần để dễ test.
 * Số liệu không bao giờ nhờ AI đếm: model nhỏ hay đếm sai.
 * ============================================================= */

export type QuickKind = 'first' | 'risk' | 'overdue' | 'soon' | 'today' | 'progress'

export interface TaskRef {
  id: string
  code: string
  title: string
  /** Nhãn hạn ngắn: "Quá hạn 2 ngày", "Hôm nay", "19/12" */
  due: string
  tone: 'overdue' | 'today' | 'soon' | 'normal' | 'done'
  /** Lý do ngắn hiện dưới tên việc: "Ưu tiên cao · đang làm dở" */
  note?: string
}

export interface QuickAnswer {
  text: string
  tasks: TaskRef[]
}

export const QUICK_LABELS: Record<QuickKind, string> = {
  first: 'Tôi nên làm việc nào trước?',
  risk: 'Việc nào có nguy cơ trễ hạn?',
  overdue: 'Việc trễ hạn',
  soon: 'Sắp đến hạn',
  today: 'Việc của tôi hôm nay',
  progress: 'Tóm tắt tiến độ',
}

/** Số ngày tới được coi là "sắp đến hạn" (tính cả hôm nay). */
export const SOON_DAYS = 3

const PRIORITY_RANK = { high: 0, medium: 1, low: 2 } as const
const mine = (t: Task, me: string) => t.assigneeId === me
const byDueThenPriority = (a: Task, b: Task) =>
  a.due.localeCompare(b.due) || PRIORITY_RANK[a.priority] - PRIORITY_RANK[b.priority] || a.key - b.key

export function toRef(t: Task): TaskRef {
  const info = dueInfo(t)
  return { id: t.id, code: `TF-${t.key}`, title: t.title, due: info.label, tone: info.tone }
}

const MAX_LIST = 8

function listAnswer(head: string, list: Task[], empty: string): QuickAnswer {
  if (!list.length) return { text: empty, tasks: [] }
  const more = list.length > MAX_LIST ? ` Mình hiện ${MAX_LIST} việc gấp nhất.` : ''
  return { text: head + more, tasks: list.slice(0, MAX_LIST).map(toRef) }
}

/** Việc tôi phải lo: việc được giao cho tôi và việc đang chờ tôi duyệt, gấp nhất trước. */
function myQueue(all: Task[], me: string): Task[] {
  return all
    .filter((t) => isOpen(t) && (mine(t, me) || (t.reviewerId === me && t.status === 'review')))
    .sort(byDueThenPriority)
}

const waitingMyReview = (t: Task, me: string) => !mine(t, me) && t.reviewerId === me && t.status === 'review'

function duePhrase(t: Task): string {
  const d = daysUntil(t.due)
  return d < 0 ? `đã trễ ${-d} ngày` : d === 0 ? 'hạn hôm nay' : d === 1 ? 'hạn ngày mai' : `còn ${d} ngày`
}

/** Lý do phụ (ngoài hạn, vì hạn đã hiện ở cột bên phải). */
function extraReasons(t: Task, me: string): string[] {
  const subsDone = t.subtasks.filter((s) => s.done).length
  return [
    waitingMyReview(t, me) ? 'chờ bạn duyệt' : '',
    t.priority === 'high' ? 'ưu tiên cao' : '',
    t.status === 'doing' ? 'đang làm dở' : '',
    t.subtasks.length ? `việc con ${subsDone}/${t.subtasks.length}` : '',
  ].filter(Boolean)
}

const capitalize = (s: string) => (s ? s[0].toUpperCase() + s.slice(1) : s)

function withNote(t: Task, note: string[]): TaskRef {
  const ref = toRef(t)
  return note.length ? { ...ref, note: capitalize(note.join(' · ')) } : ref
}

/** Vì sao việc này dễ trễ hạn; rỗng nếu chưa đáng lo. */
function riskReason(t: Task): string {
  const d = daysUntil(t.due)
  if (d < 0) return 'Cần xử lý ngay'
  if (d === 0) return 'Hạn hôm nay, chưa xong'
  if (d > SOON_DAYS) return ''
  const subsDone = t.subtasks.filter((s) => s.done).length
  if (t.status === 'todo') return `Còn ${d} ngày mà chưa bắt đầu`
  if (t.subtasks.length && subsDone / t.subtasks.length < 0.5)
    return `Còn ${d} ngày, việc con mới xong ${subsDone}/${t.subtasks.length}`
  if (d === 1 && t.status !== 'review') return 'Hạn ngày mai, vẫn đang làm'
  return ''
}

export function quickAnswer(kind: QuickKind, all: Task[], me: string): QuickAnswer {
  switch (kind) {
    case 'first': {
      const queue = myQueue(all, me)
      if (!queue.length) return { text: 'Bạn không có việc nào đang mở hay chờ duyệt. Thảnh thơi rồi! 🎉', tasks: [] }
      const top = queue[0]
      const why = [duePhrase(top), ...extraReasons(top, me)].join(', ')
      const shown = queue.slice(0, 5)
      return {
        text:
          `Bạn nên bắt đầu với TF-${top.key} (${why}). ` +
          (shown.length > 1 ? `Sau đó làm theo thứ tự dưới đây, gấp nhất trước:` : ''),
        tasks: shown.map((t) => withNote(t, extraReasons(t, me))),
      }
    }
    case 'risk': {
      const atRisk = myQueue(all, me)
        .map((t) => ({ t, why: riskReason(t) }))
        .filter((x) => x.why)
      const teamLate = all.filter((t) => isOpen(t) && !mine(t, me) && !waitingMyReview(t, me) && daysUntil(t.due) <= 0).length
      const team = teamLate ? `\nTrong nhóm còn ${teamLate} việc của người khác đã trễ hoặc hạn hôm nay.` : ''
      if (!atRisk.length)
        return { text: `Không có việc nào của bạn có nguy cơ trễ hạn trong ${SOON_DAYS} ngày tới. 👍${team}`, tasks: [] }
      const more = atRisk.length > MAX_LIST ? ` Mình hiện ${MAX_LIST} việc gấp nhất.` : ''
      return {
        text: `Có ${atRisk.length} việc của bạn có nguy cơ trễ hạn.${more}${team}`,
        tasks: atRisk.slice(0, MAX_LIST).map(({ t, why }) => ({ ...toRef(t), note: why })),
      }
    }
    case 'overdue': {
      const list = all.filter(isOverdue).sort(byDueThenPriority)
      const own = list.filter((t) => mine(t, me)).length
      return listAnswer(
        `Có ${list.length} việc đã quá hạn${own ? `, trong đó ${own} việc của bạn` : ''}.`,
        list,
        'Không có việc nào quá hạn. Tốt lắm! 🎉',
      )
    }
    case 'soon': {
      const list = all.filter((t) => isDueWithin(t, SOON_DAYS)).sort(byDueThenPriority)
      return listAnswer(
        `Có ${list.length} việc đến hạn trong ${SOON_DAYS} ngày tới (tính cả hôm nay).`,
        list,
        `Không có việc nào đến hạn trong ${SOON_DAYS} ngày tới.`,
      )
    }
    case 'today': {
      // Việc của tôi cần lo hôm nay: đã trễ hoặc hạn là hôm nay, rồi tới việc đang làm.
      const own = all.filter((t) => mine(t, me) && isOpen(t))
      const urgent = own.filter((t) => daysUntil(t.due) <= 0).sort(byDueThenPriority)
      const doing = own.filter((t) => daysUntil(t.due) > 0 && t.status === 'doing').sort(byDueThenPriority)
      const list = [...urgent, ...doing]
      if (!own.length) return { text: 'Bạn chưa được giao việc nào đang mở.', tasks: [] }
      if (!list.length)
        return listAnswer(
          'Hôm nay không có việc nào gấp. Đây là các việc gần hạn nhất của bạn:',
          [...own].sort(byDueThenPriority).slice(0, 3),
          '',
        )
      const parts = [
        urgent.length ? `${urgent.length} việc trễ hạn hoặc đến hạn hôm nay` : '',
        doing.length ? `${doing.length} việc đang làm` : '',
      ].filter(Boolean)
      return listAnswer(`Hôm nay bạn nên lo ${parts.join(' và ')}. Làm theo thứ tự dưới đây:`, list, '')
    }
    case 'progress': {
      if (!all.length) return { text: 'Chưa có công việc nào.', tasks: [] }
      const done = all.filter((t) => t.status === 'done').length
      const count = (s: Task['status']) => all.filter((t) => t.status === s).length
      const pct = Math.round((done / all.length) * 100)
      const overdue = all.filter(isOverdue).length
      const ownOpen = all.filter((t) => mine(t, me) && isOpen(t)).length
      const text =
        `Tổng ${all.length} việc, đã xong ${done} (${pct}%).\n` +
        `• ${STATUS_LABELS.todo}: ${count('todo')} · ${STATUS_LABELS.doing}: ${count('doing')} · ${STATUS_LABELS.review}: ${count('review')}\n` +
        `• Quá hạn: ${overdue}\n` +
        `• Việc của bạn đang mở: ${ownOpen}`
      return { text, tasks: [] }
    }
  }
}

export interface Greeting {
  text: string
  /** Số việc của tôi đã quá hạn (chấm đỏ trên robot) */
  myOverdue: number
}

export function greet(all: Task[], me: string, name: string): Greeting {
  const myOverdue = all.filter((t) => mine(t, me) && isOverdue(t)).length
  const mySoon = all.filter((t) => mine(t, me) && isDueWithin(t, SOON_DAYS)).length
  const hello = `Chào ${name || 'bạn'}! Mình là Trợ lý TaskFlow.`
  const status =
    myOverdue || mySoon
      ? ` Bạn đang có ${[myOverdue ? `${myOverdue} việc trễ hạn` : '', mySoon ? `${mySoon} việc sắp đến hạn` : '']
          .filter(Boolean)
          .join(' và ')}.`
      : ' Bạn không có việc nào trễ hay sắp đến hạn.'
  return { text: `${hello}${status} Chọn một câu hỏi nhanh hoặc hỏi mình bất cứ điều gì về công việc.`, myOverdue }
}

/** Giới hạn số việc gửi cho AI: model nhỏ đọc prompt dài rất chậm trên CPU. */
export const CONTEXT_MAX_TASKS = 30

const TEAM_RE =
  /nhóm|người khác|thành viên|đồng đội|mọi người|\bteam\b|dự án|project|của ai|\bai (đang|làm|phụ trách|được giao|chịu trách nhiệm|nhận)/i

/**
 * Câu hỏi có cần tới việc của người khác không. Không cần thì chỉ gửi việc của mình:
 * prompt ngắn hơn nên AI đọc nhanh hơn vài giây.
 */
export function needsTeam(text: string, all: Task[], me: string): boolean {
  if (TEAM_RE.test(text)) return true
  // Nhắc tới mã một việc không phải của mình
  for (const m of text.matchAll(/\bTF-(\d+)\b/gi)) {
    const t = all.find((x) => x.key === Number(m[1]))
    if (t && !mine(t, me)) return true
  }
  return false
}

/** Số ngày từ hôm nay tới Chủ nhật tuần này. */
export const daysToSunday = (today: string) => (7 - new Date(`${today}T00:00:00Z`).getUTCDay()) % 7

/** ", trong tuần này" / ", tuần sau": ghi sẵn vì model nhỏ hay tính sai tuần. */
function weekNote(daysLeft: number, today: string): string {
  const toSunday = daysToSunday(today)
  return daysLeft <= toSunday ? ', trong tuần này' : daysLeft <= toSunday + 7 ? ', tuần sau' : ''
}

export interface ContextOptions {
  /** Gửi chi tiết việc của người khác (mặc định có) */
  includeTeam?: boolean
  today?: string
  /** Tên người phụ trách theo id: thiếu tên thì AI không trả lời được "ai làm việc này" và hay đoán bừa */
  nameOf?: (id: string) => string
}

/**
 * Bản tóm tắt công việc gửi kèm câu hỏi cho AI. Chỉ việc chưa xong, gấp nhất trước;
 * số liệu tổng đã được đếm sẵn để AI khỏi phải tự đếm.
 */
export function buildContext(all: Task[], projects: Project[], me: string, opts: ContextOptions = {}): string {
  const { includeTeam = true, today = todayISO(), nameOf } = opts
  const open = all.filter(isOpen).sort(byDueThenPriority)
  const projectName = (id: string) => projects.find((p) => p.id === id)?.name ?? 'không rõ'
  const line = (t: Task) => {
    const d = daysUntil(t.due, today)
    // Ghi rõ bằng chữ để model nhỏ khỏi phải tự so ngày
    const when = d < 0 ? `ĐÃ TRỄ ${-d} ngày` : d === 0 ? 'HẠN HÔM NAY' : `còn ${d} ngày${weekNote(d, today)}`
    const subs = t.subtasks.length ? ` | việc con ${t.subtasks.filter((s) => s.done).length}/${t.subtasks.length}` : ''
    const who = !nameOf ? '' : ` | người làm: ${!t.assigneeId ? 'chưa giao' : t.assigneeId === me ? 'tôi' : nameOf(t.assigneeId)}`
    return `- TF-${t.key} | ${t.title.slice(0, 120)} | ${when} (hạn ${shortDate(t.due)}) | ${STATUS_LABELS[t.status]} | ${PRIORITY_LABELS[t.priority]} | ${projectName(t.projectId)}${who}${subs}`
  }

  // Tách riêng việc của tôi: model 4B hay lẫn việc người khác vào câu trả lời "tôi nên làm gì"
  const own = open.filter((t) => mine(t, me))
  const review = open.filter((t) => !mine(t, me) && t.reviewerId === me && t.status === 'review')
  const others = open.filter((t) => !mine(t, me) && !review.includes(t))
  const budget = Math.max(0, CONTEXT_MAX_TASKS - own.length - review.length)
  const shownOthers = others.slice(0, budget)
  const hiddenOthers = others.length - shownOthers.length

  const head =
    `Tổng: ${all.length} việc, ${all.length - open.length} đã hoàn tất, ${open.length} đang mở, ${open.filter(isOverdue).length} quá hạn, ` +
    `${open.filter((t) => isDueWithin(t, SOON_DAYS)).length} đến hạn trong ${SOON_DAYS} ngày. ` +
    `Việc của tôi đang mở: ${own.length}.`
  const section = (title: string, list: Task[], empty: string) =>
    `${title}:\n${list.length ? list.map(line).join('\n') : empty}`

  return [
    head,
    section(`VIỆC CỦA TÔI (${own.length}, đã xếp gấp nhất trước)`, own.slice(0, CONTEXT_MAX_TASKS), '(không có)'),
    ...(review.length ? [section(`VIỆC CHỜ TÔI DUYỆT (${review.length})`, review, '')] : []),
    includeTeam
      ? section('VIỆC CỦA NGƯỜI KHÁC TRONG NHÓM (chỉ để tham khảo)', shownOthers, '(không có)') +
        (hiddenOthers > 0 ? `\n(và ${hiddenOthers} việc khác hạn xa hơn)` : '')
      : `VIỆC CỦA NGƯỜI KHÁC TRONG NHÓM: ${others.length} việc đang mở (không gửi chi tiết).`,
  ].join('\n')
}

export type Segment =
  | { kind: 'text'; text: string }
  | { kind: 'bold'; text: string }
  | { kind: 'task'; code: string; title?: string }

/**
 * Tách câu trả lời của AI thành đoạn chữ, chữ đậm (**...**) và mã công việc (TF-123) để hiển thị
 * an toàn bằng template (không dùng v-html). Mã không tồn tại thì giữ nguyên là chữ.
 * exists trả về tên việc thì nút hiện tên thay cho mã, và bỏ phần nhắc lại tên ngay sau mã ("TF-9 «Tên»").
 */
export function segment(text: string, exists: (code: string) => boolean | string): Segment[] {
  const out: Segment[] = []
  // **đậm** | *nghiêng* (bỏ dấu sao, hiện như chữ thường) | TF-123
  const re = /\*\*(.+?)\*\*|(?<![*\w])\*(?!\s)([^*\n]+?)\*(?![*\w])|\bTF-(\d+)\b/g
  let last = 0
  for (let m = re.exec(text); m; m = re.exec(text)) {
    if (m.index > last) out.push({ kind: 'text', text: text.slice(last, m.index) })
    if (m[2] !== undefined) {
      out.push(...segment(m[2], exists))
    } else if (m[1] !== undefined) {
      // Chữ đậm có thể chứa mã việc: tách tiếp bên trong
      for (const inner of segment(m[1], exists))
        out.push(inner.kind === 'text' ? { kind: 'bold', text: inner.text } : inner)
    } else {
      const code = `TF-${m[3]}`
      const hit = exists(code)
      out.push(!hit ? { kind: 'text', text: code } : typeof hit === 'string' ? { kind: 'task', code, title: hit } : { kind: 'task', code })
      if (typeof hit === 'string') re.lastIndex += repeatedTitle(text.slice(re.lastIndex), hit)
    }
    last = re.lastIndex
  }
  if (last < text.length) out.push({ kind: 'text', text: text.slice(last) })
  return out
}
