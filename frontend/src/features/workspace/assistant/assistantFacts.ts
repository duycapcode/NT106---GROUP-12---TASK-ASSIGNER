import { PRIORITY_LABELS, STATUS_LABELS } from '../data/constants'
import { isDueWithin, isOpen, isOverdue } from '../composables/useInsights'
import { daysUntil, shortDate } from '../tasks/taskFormat'
import type { Project, Task } from '../types'
import { normalizeText } from '@/shared/utils/text'
import { todayISO } from '../utils/format'
import { peopleIn } from './answerCheck'
import { daysToSunday, quickAnswer, SOON_DAYS, toRef, type QuickAnswer, type QuickKind } from './assistantBrain'

/* =============================================================
 * Câu hỏi về DỮ KIỆN (hạn, ai làm, trạng thái, đếm, danh sách) được trả lời bằng code
 * từ dữ liệu thật, không qua AI: model 4B chạy local hay đếm sai, nhầm ngày, bịa người.
 * AI chỉ dùng cho câu cần suy nghĩ/gợi ý (lập kế hoạch, cách làm, viết lời nhắn...).
 * ============================================================= */

export interface FactInput {
  question: string
  tasks: Task[]
  projects: Project[]
  me: string
  /** Tên hiển thị của một người theo id */
  nameOf: (id: string) => string
  /** Những người có trong công việc (id + tên) để nhận ra tên trong câu hỏi */
  people: { id: string; name: string }[]
  today?: string
}

/** Câu xin gợi ý / giải thích: để AI trả lời. */
const ADVICE =
  /\b(tai sao|vi sao|lam sao|lam the nao|the nao de|cach|goi y|de xuat|ke hoach|chia nho|chia viec|phan cong|viet|soan|nhan xet|danh gia|tom tat|giai thich|nen lam the nao|co nen)\b/

const has = (q: string, re: RegExp) => re.test(q)
const MAX = 8

/** Hỏi việc của riêng mình. "nhóm mình", "nhóm của tụi mình" là nói về cả nhóm nên không tính. */
const isMine = (q: string) =>
  /\b(toi|minh|t)\b/.test(q.replace(/\bnhom (cua )?((tui|bon|chung) )?(toi|minh|em|ta)\b/g, 'nhom'))
/** Hỏi về cả nhóm ("hôm nay nhóm có gì"): xét việc của mọi người, không chỉ của người hỏi. */
const wholeTeam = (q: string) => !isMine(q) && /\b(nhom|moi nguoi|team|thanh vien|ca doi)\b/.test(q)

function dueText(t: Task, today: string): string {
  const d = daysUntil(t.due, today)
  const when = d < 0 ? `đã trễ ${-d} ngày` : d === 0 ? 'hạn hôm nay' : `còn ${d} ngày`
  return `hạn ${shortDate(t.due)} (${when})`
}

function list(head: string, items: Task[], empty: string): QuickAnswer {
  if (!items.length) return { text: empty, tasks: [] }
  const more = items.length > MAX ? ` Mình hiện ${MAX} việc gấp nhất.` : ''
  return { text: head + more, tasks: items.slice(0, MAX).map(toRef) }
}

const byDue = (a: Task, b: Task) => a.due.localeCompare(b.due)

/** Người được nhắc tên trong câu hỏi (xem peopleIn: tên một chữ phải đúng dấu, "mình" không phải "Minh"). */
function findPerson(question: string, people: FactInput['people'], me: string): { id: string; name: string } | null {
  const others = people.filter((p) => p.id !== me && p.name.trim())
  const hit = peopleIn(question, others.map((p) => p.name))
  return hit.length === 1 ? (others.find((p) => p.name === hit[0]) ?? null) : null
}

function findProject(q: string, projects: Project[]): Project | null {
  return projects.find((p) => p.name.trim() && q.includes(normalizeText(p.name))) ?? null
}

/** Câu hỏi về một việc cụ thể theo mã TF-n. */
function aboutTask(q: string, code: number, inp: FactInput, today: string): QuickAnswer | null {
  const t = inp.tasks.find((x) => x.key === code)
  if (!t) return { text: `Không có công việc nào mã TF-${code}. Bạn kiểm tra lại mã giúp mình nhé.`, tasks: [] }
  const who = t.assigneeId ? (t.assigneeId === inp.me ? 'bạn' : inp.nameOf(t.assigneeId)) : 'chưa giao cho ai'
  const subs = t.subtasks.length ? `, việc con xong ${t.subtasks.filter((s) => s.done).length}/${t.subtasks.length}` : ''
  const project = inp.projects.find((p) => p.id === t.projectId)?.name
  const parts: string[] = []
  if (has(q, /\b(han|deadline|khi nao|bao gio|ngay nao|may gio|tre|qua han)\b/))
    parts.push(t.status === 'done' ? `đã hoàn tất (hạn ${shortDate(t.due)})` : dueText(t, today))
  if (has(q, /\b(ai|nguoi|phu trach|duoc giao|giao cho|cua ai)\b/)) parts.push(`người phụ trách: ${who}`)
  if (has(q, /\b(trang thai|tinh trang|tien do|xong chua|den dau|dang o)\b/)) parts.push(`${STATUS_LABELS[t.status]}${subs}`)
  if (has(q, /\b(uu tien)\b/)) parts.push(PRIORITY_LABELS[t.priority])
  if (!parts.length) {
    // Hỏi chung về việc đó ("TF-157 là gì?"): thông tin cơ bản; còn hỏi cách làm thì để AI
    if (ADVICE.test(q)) return null
    parts.push(STATUS_LABELS[t.status] + subs, t.status === 'done' ? `hạn ${shortDate(t.due)}` : dueText(t, today), `người phụ trách: ${who}`, PRIORITY_LABELS[t.priority])
  }
  return {
    text: `TF-${t.key} «${t.title}»${project ? ` (${project})` : ''}: ${parts.join('; ')}.`,
    tasks: [toRef(t)],
  }
}

/** Đếm: luôn tính bằng code. */
function count(q: string, inp: FactInput): QuickAnswer | null {
  if (!has(q, /\b(bao nhieu|may viec|may cong viec|so viec|so luong|dem)\b/)) return null
  const all = inp.tasks
  const project = findProject(q, inp.projects)
  const scope = project ? all.filter((t) => t.projectId === project.id) : all
  const where = project ? ` trong dự án ${project.name}` : ''
  const mineOnly = isMine(q) && !project
  const pool = mineOnly ? scope.filter((t) => t.assigneeId === inp.me) : scope
  const whose = mineOnly ? ' của bạn' : ''
  if (has(q, /\b(qua han|tre han|bi tre|da tre)\b/)) {
    const n = pool.filter((t) => isOverdue(t)).length
    return list(`Có ${n} việc${whose} đã quá hạn${where}.`, pool.filter(isOverdue).sort(byDue), `Không có việc${whose} nào quá hạn${where}.`)
  }
  if (has(q, /\b(xong|hoan tat|hoan thanh|da lam)\b/) && !has(q, /\b(chua xong|chua hoan)\b/)) {
    const n = pool.filter((t) => t.status === 'done').length
    return { text: `Đã hoàn tất ${n}/${pool.length} việc${whose}${where}.`, tasks: [] }
  }
  if (has(q, /\b(den han|sap den han|sap het han)\b/)) {
    const soon = pool.filter((t) => isDueWithin(t, SOON_DAYS)).sort(byDue)
    return list(`Có ${soon.length} việc${whose} đến hạn trong ${SOON_DAYS} ngày tới${where}.`, soon, `Không có việc${whose} nào đến hạn trong ${SOON_DAYS} ngày tới${where}.`)
  }
  const open = pool.filter(isOpen).sort(byDue)
  if (has(q, /\b(chua xong|dang mo|con lai|con|chua lam|dang lam)\b/) || project || mineOnly) {
    const doing = has(q, /\bdang lam\b/) ? open.filter((t) => t.status === 'doing') : open
    const label = has(q, /\bdang lam\b/) ? 'đang làm' : 'chưa xong'
    return list(`Có ${doing.length} việc${whose} ${label}${where}.`, doing, `Không còn việc${whose} nào ${label}${where}.`)
  }
  return quickAnswer('progress', all, inp.me)
}

/** Danh sách việc của một người được nhắc tên. */
function personTasks(q: string, inp: FactInput, today: string): QuickAnswer | null {
  const p = findPerson(inp.question, inp.people, inp.me)
  if (!p || ADVICE.test(q)) return null
  const own = inp.tasks.filter((t) => t.assigneeId === p.id && isOpen(t)).sort(byDue)
  if (has(q, /\b(qua han|tre)\b/)) {
    const late = own.filter((t) => daysUntil(t.due, today) < 0)
    return list(`${p.name} có ${late.length} việc đã quá hạn.`, late, `${p.name} không có việc nào quá hạn.`)
  }
  if (has(q, /\b(sap den han|den han|sap toi han|gan han|han)\b/)) {
    const soon = own.filter((t) => daysUntil(t.due, today) <= SOON_DAYS)
    return list(`${p.name} có ${soon.length} việc đến hạn trong ${SOON_DAYS} ngày tới (tính cả việc đã trễ).`, soon,
      `${p.name} không có việc nào đến hạn trong ${SOON_DAYS} ngày tới.`)
  }
  if (has(q, /\bdang lam\b/) && !has(q, /\b(nhung viec|viec gi|lam gi)\b/)) {
    const doing = own.filter((t) => t.status === 'doing')
    return list(`${p.name} đang làm ${doing.length} việc.`, doing, `${p.name} chưa có việc nào ở trạng thái Đang làm.`)
  }
  return list(`${p.name} đang phụ trách ${own.length} việc chưa xong:`, own, `${p.name} không có việc nào chưa xong.`)
}

/** Câu gõ tay ứng với một câu hỏi nhanh (trễ hạn, hôm nay, làm gì trước, sắp đến hạn...). */
function quickKindOf(q: string): QuickKind | null {
  if (has(q, /\b(nguy co|rui ro)\b/)) return 'risk'
  if (has(q, /\b(qua han|tre han|bi tre|da tre|dang tre)\b/)) return 'overdue'
  if (has(q, /\b(lam gi truoc|bat dau tu|bat dau voi|nen lam gi|uu tien lam|lam viec nao truoc|viec nao truoc)\b/)) return 'first'
  if (has(q, /\b(sap den han|sap het han|sap toi han|\d+ ngay toi)\b/)) return 'soon'
  if (has(q, /\bhom nay\b/)) return 'today'
  if (has(q, /\btien do\b/)) return 'progress'
  return null
}

/**
 * Trả lời câu hỏi dữ kiện bằng code; null nếu câu này cần AI (gợi ý, giải thích, viết...).
 */
/** "Tóm tắt tình hình các việc": đếm theo trạng thái; hỏi riêng việc đang làm thì liệt kê việc đang làm. */
function overview(q: string, inp: FactInput, today: string): QuickAnswer {
  const mineOnly = isMine(q)
  const open = inp.tasks.filter((t) => isOpen(t) && (!mineOnly || t.assigneeId === inp.me)).sort(byDue)
  const whose = mineOnly ? ' của bạn' : ''
  const of = (s: Task['status']) => open.filter((t) => t.status === s)
  if (has(q, /\bdang lam\b/)) {
    const doing = of('doing')
    const who = doing.map((t) => `TF-${t.key} (${t.assigneeId ? inp.nameOf(t.assigneeId) : 'chưa giao'})`).join(', ')
    return list(`Có ${doing.length} việc${whose} đang làm: ${who}.`, doing, `Không có việc${whose} nào đang làm.`)
  }
  const late = open.filter((t) => daysUntil(t.due, today) < 0).length
  const head =
    `Còn ${open.length} việc${whose} chưa xong: ${of('doing').length} đang làm, ${of('review').length} chờ duyệt, ` +
    `${of('todo').length} cần làm${late ? `; ${late} việc đã trễ hạn` : ''}.`
  return list(head, open, `Không còn việc${whose} nào chưa xong.`)
}

/** Việc chờ duyệt kèm người duyệt (AI không có thông tin người duyệt nên hay đoán bừa). */
function reviewList(inp: FactInput): QuickAnswer {
  const pool = inp.tasks.filter((t) => t.status === 'review').sort(byDue)
  const who = pool.map((t) => `TF-${t.key}: ${t.reviewerId ? inp.nameOf(t.reviewerId) : 'chưa chỉ định'}`).join('; ')
  return list(`Có ${pool.length} việc chờ duyệt. Người duyệt: ${who}.`, pool, 'Không có việc nào đang chờ duyệt.')
}

/** Câu hỏi về cả nhóm: hôm nay có gì, làm gì trước, việc nào dễ trễ. Kèm tên người làm từng việc. */
function teamAnswer(kind: 'today' | 'first' | 'risk', inp: FactInput, today: string): QuickAnswer {
  const open = inp.tasks.filter(isOpen).sort(byDue)
  if (!open.length) return { text: 'Nhóm không có việc nào đang mở.', tasks: [] }
  const left = (t: Task) => daysUntil(t.due, today)
  const who = (t: Task) => (!t.assigneeId ? 'Chưa giao ai' : t.assigneeId === inp.me ? 'Bạn' : inp.nameOf(t.assigneeId))
  const show = (head: string, items: Task[], empty = ''): QuickAnswer => {
    const a = list(head, items, empty)
    return { ...a, tasks: a.tasks.map((ref, i) => ({ ...ref, note: who(items[i]) })) }
  }
  if (kind === 'risk') {
    const risky = open.filter((t) => left(t) <= 0 || (left(t) <= SOON_DAYS && t.status === 'todo') || (left(t) === 1 && t.status === 'doing'))
    return show(`Có ${risky.length} việc của nhóm có nguy cơ trễ hạn:`, risky, `Nhóm không có việc nào có nguy cơ trễ hạn trong ${SOON_DAYS} ngày tới. 👍`)
  }
  if (kind === 'first') return show(`Nhóm nên bắt đầu với TF-${open[0].key} (${dueText(open[0], today)}). Thứ tự gấp nhất trước:`, open.slice(0, 5))
  const urgent = open.filter((t) => left(t) <= 0)
  const doing = open.filter((t) => left(t) > 0 && t.status === 'doing')
  const soon = open.filter((t) => !urgent.includes(t) && !doing.includes(t) && left(t) <= SOON_DAYS)
  const shown = [...urgent, ...doing, ...soon]
  if (!shown.length) return show('Hôm nay nhóm không có việc nào gấp. Các việc gần hạn nhất:', open.slice(0, 5))
  const parts = [
    urgent.length ? `${urgent.length} việc trễ hạn hoặc đến hạn hôm nay` : '',
    doing.length ? `${doing.length} việc đang làm` : '',
    soon.length ? `${soon.length} việc đến hạn trong ${SOON_DAYS} ngày tới` : '',
  ].filter(Boolean)
  const rest = open.length - shown.length
  return show(`Hôm nay nhóm có ${parts.join(', ')}${rest ? ` (còn ${rest} việc khác hạn xa hơn)` : ''}:`, shown)
}

export function factAnswer(inp: FactInput): QuickAnswer | null {
  const today = inp.today ?? todayISO()
  const q = normalizeText(inp.question).replace(/[^\p{L}\p{N}\s-]+/gu, ' ').replace(/\s+/g, ' ').trim()
  if (!q) return null

  const code = /\btf-?\s?(\d+)\b/.exec(q)
  if (code) return aboutTask(q, Number(code[1]), inp, today)
  // "Tóm tắt tình hình các việc" là câu dữ kiện; "tóm tắt" khác (cuộc trò chuyện, cách viết...) vẫn để AI
  if (has(q, /\b(tom tat|tinh hinh)\b/) && has(q, /\bviec\b/) && !has(q, /\b(goi y|nen|de xuat|cach)\b/)) {
    return overview(q, inp, today)
  }
  if (ADVICE.test(q)) return null
  if (has(q, /\bcho duyet\b/) || has(q, /\bai (can |se |dang )?duyet\b/)) return reviewList(inp)

  const counted = count(q, inp)
  if (counted) return counted

  const person = personTasks(q, inp, today)
  if (person) return person

  if (has(q, /\buu tien cao\b/)) {
    const pool = inp.tasks.filter((t) => isOpen(t) && t.priority === 'high')
    const mine = isMine(q) ? pool.filter((t) => t.assigneeId === inp.me) : pool
    return list(`Có ${mine.length} việc ưu tiên cao chưa xong${mine === pool ? '' : ' của bạn'}:`, mine.sort(byDue),
      'Không có việc ưu tiên cao nào chưa xong.')
  }

  // "Hôm nay có việc gì đến hạn?": chỉ việc hạn đúng hôm nay (khác câu "hôm nay nên lo gì")
  if (has(q, /\bhom nay\b/) && has(q, /\b(den han|het han|han)\b/) && !has(q, /\b(nen|lam gi truoc)\b/)) {
    const pool = inp.tasks.filter((t) => isOpen(t) && daysUntil(t.due, today) === 0)
    const mineOnly = isMine(q)
    const due = (mineOnly ? pool.filter((t) => t.assigneeId === inp.me) : pool).sort(byDue)
    const whose = mineOnly ? ' của bạn' : ''
    return list(`Có ${due.length} việc${whose} hạn hôm nay:`, due, `Không có việc${whose} nào hạn hôm nay.`)
  }

  const mineOnly = isMine(q)
  const openPool = inp.tasks.filter((t) => isOpen(t) && (!mineOnly || t.assigneeId === inp.me)).sort(byDue)
  const whose = mineOnly ? ' của bạn' : ''
  if (has(q, /\b(han gan nhat|sap toi nhat|gap nhat)\b/)) {
    const first = openPool[0]
    if (!first) return { text: `Không có việc${whose} nào chưa xong.`, tasks: [] }
    const same = openPool.filter((t) => t.due === first.due)
    return list(`Việc${whose} hạn gần nhất: ${dueText(first, today)}.`, same, '')
  }
  if (has(q, /\b(viec nao|nhung viec|viec gi)\b/) && has(q, /\bdang lam\b/)) {
    const doing = openPool.filter((t) => t.status === 'doing')
    return list(`Có ${doing.length} việc${whose} đang làm:`, doing, `Không có việc${whose} nào đang làm.`)
  }

  const kind = quickKindOf(q)
  // Tuần này = tới hết Chủ nhật, không phải 3 ngày tới
  if (!kind && has(q, /\btuan nay\b/)) {
    const toSunday = daysToSunday(today)
    const week = openPool.filter((t) => daysUntil(t.due, today) >= 0 && daysUntil(t.due, today) <= toSunday)
    return list(`Có ${week.length} việc${whose} đến hạn trong tuần này (tới hết Chủ nhật):`, week,
      `Không có việc${whose} nào đến hạn trong tuần này (tới hết Chủ nhật).`)
  }
  if (!kind) return null
  if (wholeTeam(q) && (kind === 'today' || kind === 'first' || kind === 'risk')) return teamAnswer(kind, inp, today)
  // "Việc của tôi sắp đến hạn / quá hạn": không liệt kê việc của người khác
  const pool = mineOnly && (kind === 'soon' || kind === 'overdue') ? inp.tasks.filter((t) => t.assigneeId === inp.me) : inp.tasks
  return quickAnswer(kind, pool, inp.me)
}
