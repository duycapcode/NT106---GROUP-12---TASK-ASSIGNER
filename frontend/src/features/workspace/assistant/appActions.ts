import type { Task } from '../types'
import { CREATE_RE, HOW_RE, dueText, fold, isQuestion, maskTitles, unwrap, type CommandContext, type TaskCommand } from './assistantActions'

/* =============================================================
 * Các lệnh ngoài việc lớn mà trợ lý làm được: việc con, bình luận, nhóm, kênh chat, tin nhắn, lịch.
 * AI trên máy chủ chọn lệnh (xem backend AiTaskTools.App.cs), ở đây chỉ: nhận ra câu nào cần gửi, kiểm khuôn lệnh,
 * mô tả bằng chữ. Như lệnh về việc: hiện thẻ, người dùng bấm Xác nhận mới chạy (appRunner.ts).
 * ============================================================= */

/** Người trên thẻ, kèm tên vì có thể chưa chung nhóm nào với mình */
export interface PersonRef { id: string; name: string }

export type AppCommand =
  | { kind: 'subtasks'; taskId: string; items: string[] }
  | { kind: 'subtask-update'; taskId: string; subtaskIds: string[]; done?: boolean; title?: string }
  | { kind: 'subtask-delete'; taskId: string; subtaskIds: string[] }
  | { kind: 'comment'; taskId: string; text: string }
  | { kind: 'group-create'; name: string; members: PersonRef[] }
  | { kind: 'group-rename'; groupId: string | null; name: string }
  | { kind: 'group-add'; groupId: string | null; members: PersonRef[] }
  | { kind: 'group-invite'; groupId: string | null }
  | { kind: 'channel-create'; groupId: string | null; name: string; channelType: 'text' | 'announcement' }
  | { kind: 'channel-rename'; groupId: string; channelId: string; name: string }
  | { kind: 'channel-delete'; groupId: string; channelId: string }
  | { kind: 'message'; groupId: string | null; channelId: string | null; text: string }
  | { kind: 'event'; title: string; date: string; start: string; end: string; location: string; members: PersonRef[] }

export type AnyCommand = TaskCommand | AppCommand

export const isTaskCommand = (c: AnyCommand): c is TaskCommand => c.kind === 'create' || c.kind === 'update' || c.kind === 'delete'

/** Lệnh xoá: phải bấm nút trên thẻ, nhắn "ok" không chạy */
export const isDestructive = (c: AnyCommand) => c.kind === 'delete' || c.kind === 'subtask-delete' || c.kind === 'channel-delete'

export const APP_TITLES: Record<AppCommand['kind'], string> = {
  subtasks: 'Thêm việc con',
  'subtask-update': 'Sửa việc con',
  'subtask-delete': 'Xoá việc con',
  comment: 'Bình luận vào công việc',
  'group-create': 'Tạo nhóm',
  'group-rename': 'Đổi tên nhóm',
  'group-add': 'Thêm người vào nhóm',
  'group-invite': 'Tạo link mời vào nhóm',
  'channel-create': 'Tạo kênh chat',
  'channel-rename': 'Đổi tên kênh',
  'channel-delete': 'Xoá kênh',
  message: 'Gửi tin nhắn',
  event: 'Tạo sự kiện',
}

/* ---------------- Câu nào cần các lệnh này ---------------- */

const FILL = String.raw`(?:(?:giup|cho|ho)\s+(?:minh|toi|em|t|tui)\s+|(?:mot|1|cai|them|cac|may)\s+)*`
const JOIN = String.raw`(?:\b(?:va|roi|sau do|dong thoi)\s+|[,;\n]\s*)`
const GROUP = String.raw`(?:nhom|group|gr|box|phong)`
const EVENT_RE = new RegExp(String.raw`(?:^|\s)(?:tao|them|dat|len|lap|hen|ghi)\s+${FILL}(?:lich\s+(?:hop|hen|gap)|(?:cuoc|buoi)\s+(?:hop|hen|gap)|su kien|meeting)\b`)
const GROUP_RE = new RegExp(String.raw`(?:^|\s)(?:tao|lap|them|xoa|giai tan|doi ten|roi|roi khoi|thoat)\s+${FILL}(?:${GROUP}|kenh|channel)\b`)
const JOINED_GROUP_RE = new RegExp(JOIN + String.raw`(?:tao|lap|them)\s+${FILL}(?:${GROUP}|kenh|channel)\b`)
const MEMBER_RE = new RegExp(String.raw`(?:^|\s)(?:them|moi|add|cho|keo|duoi|kick)\s.{1,80}\s(?:vao|vo|tham gia|khoi|ra khoi)\s+(?:cai\s+)?${GROUP}\b`)
const INVITE_RE = /(^|\s)(tao|lay|gui|cho|xin)\b.{0,30}\b(ma moi|link moi|loi moi|link nhom|ma nhom|link tham gia)\b/
const MESSAGE_RE = new RegExp(String.raw`(?:^|\s)(?:gui(?!\s+duyet)|post|nhan\s+(?:tin|vao|cho|len)|dang\s+(?:tin|len|vao|thong bao)|(?:thong bao|bao)\s+(?:cho|voi|toi|len|vao))\s.{0,300}?\b(?:kenh|${GROUP}|moi nguoi)\b|(?:^|\s)(?:thong bao|gui|nhan)\s+(?:ca\s+)?(?:kenh|${GROUP}|moi nguoi)\b`)
const COMMENT_RE = /(^|\s)((them|viet|ghi|de lai|xoa)\s+(mot\s+|1\s+)?)?(binh luan|comment|cmt)\s+(?!nao\b|gi\b|moi\b|cua\b|chua\b)/
const DETAIL_RE = /(^|\s)(them|ghi|sua|doi|viet|cap nhat|dat|bo)\s.{0,80}?\bmo ta\b|(^|\s)(doi|dat|chon|sua|them|bo|set|cho)\s.{0,80}?\bnguoi duyet\b|\bnguoi duyet la\b|(^|\s)(?:de|nho|cho) (?!duyet\b|toi duyet\b).{1,40}? duyet (viec|task|_)/
const SUB_RE = /\b(viec|task|muc)\s+con\b|\bsubtask|\bcheck ?list\b|\bdau muc\b|\bchia nho\b|\b(chia|tach)\b.{0,120}\b(buoc|phan|nhieu viec|viec nho)\b|\btach\s+(viec|task|_)|\bchia\s+(viec|task|_)(?!.*\bcho\b)|\b(them|cac|\d)\s+buoc\b/
const SUB_VERB_RE = /(^|\s)(tao|them|chia|tach|xoa|bo|danh dau|tick|doi|sua|lap|viet|ghi|goi y|de xuat|gom)\b/
const ASKING_RE = /\b(nao|chua|may|bao nhieu|gi)\b/

/** "bạn có thể tạo nhóm X được không?" là lời nhờ, không phải câu hỏi cách làm */
const polite = (f: string) =>
  f.replace(/^(?:ban|em|ad|bot)?\s*co the\s+/, (s) => ' '.repeat(s.length))
    .replace(/\s*,?\s*(?:duoc khong|duoc ko|dc khong|dc ko|dc k|khong)\s*\?*\s*$/, (s) => ' '.repeat(s.length))

/**
 * Câu nhờ làm gì đó với việc con, nhóm, kênh, tin nhắn, lịch họp: phải gửi cho AI chọn công cụ. Xét trước parseCommand, vì
 * code đọc "đánh dấu xong việc con A của việc B" sẽ thành xong cả việc B.
 */
export function needsAppTools(question: string, ctx: CommandContext): boolean {
  const text = unwrap(question)
  const full = fold(text)
  const f = polite(full)
  if (!f.trim() || HOW_RE.test(f) || (f === full && isQuestion(f))) return false
  // Tên việc có sẵn và chữ trong ngoặc kép không phải lệnh
  const bare = maskTitles(f, ctx).replace(/["“«][^"”»]*["”»]/g, (s) => '_'.repeat(s.length))

  // "việc nhờ An", "việc nhớ làm" bỏ dấu cũng thành "viec nho"
  const small = /\bviec nho\b/.exec(bare)
  const isSmall = !!small && /nh(o|ỏ)$/iu.test(text.slice(small.index, small.index + small[0].length).normalize('NFC'))
  if ((isSmall || SUB_RE.test(bare)) && (SUB_VERB_RE.test(bare) || (/\b(xong|hoan thanh)\b/.test(bare) && !ASKING_RE.test(bare)))) return true

  const create = CREATE_RE.exec(bare)
  const event = EVENT_RE.exec(bare)
  if (event && (!create || event.index <= create.index)) return true
  // "tạo việc Lập nhóm nghiên cứu": tạo việc, phần sau là tên việc, trừ khi nói rõ là làm thêm việc khác
  if (create) return JOINED_GROUP_RE.test(bare)

  // "nhắn", "đăng" bỏ dấu trùng với "nhân", "đang": có dấu thì xét theo chữ có dấu
  const raw = text.toLowerCase().normalize('NFC')
  const said = /(^|\s)(nhắn|đăng)\s.*(kênh|nhóm|group|mọi người)/u.test(raw)
  const lookalike = /(^|\s)(nhân|nhận|đang)\s/u.test(raw)
  return GROUP_RE.test(bare) || MEMBER_RE.test(bare) || INVITE_RE.test(bare) || said || (!lookalike && MESSAGE_RE.test(bare))
    || COMMENT_RE.test(bare) || DETAIL_RE.test(bare)
}

/* ---------------- Kiểm khuôn lệnh máy chủ trả về ---------------- */

const str = (v: unknown, max: number) => (typeof v === 'string' ? v.trim().slice(0, max) : '')
const idOrNull = (v: unknown) => (typeof v === 'string' && v ? v : null)
const strings = (v: unknown, max: number) =>
  Array.isArray(v) ? v.map((x) => str(x, max)).filter(Boolean) : []
const people = (v: unknown): PersonRef[] =>
  Array.isArray(v)
    ? v.flatMap((x: { id?: unknown; name?: unknown } | null) =>
        x && typeof x.id === 'string' && typeof x.name === 'string' ? [{ id: x.id, name: x.name }] : [])
    : []

export function toAppCommand(raw: unknown): AppCommand | null {
  if (!raw || typeof raw !== 'object') return null
  const c = raw as Record<string, unknown>
  const taskId = idOrNull(c.taskId)
  const groupId = idOrNull(c.groupId)
  const channelId = idOrNull(c.channelId)
  const name = str(c.name, 60)
  switch (c.kind) {
    case 'subtasks': {
      const items = strings(c.items, 200).slice(0, 30)
      return taskId && items.length ? { kind: c.kind, taskId, items } : null
    }
    case 'subtask-update': {
      const subtaskIds = strings(c.subtaskIds, 40)
      const title = str(c.title, 200)
      if (!taskId || !subtaskIds.length) return null
      if (title) return subtaskIds.length === 1 ? { kind: c.kind, taskId, subtaskIds, title } : null
      return typeof c.done === 'boolean' ? { kind: c.kind, taskId, subtaskIds, done: c.done } : null
    }
    case 'subtask-delete': {
      const subtaskIds = strings(c.subtaskIds, 40)
      return taskId && subtaskIds.length ? { kind: c.kind, taskId, subtaskIds } : null
    }
    case 'comment': {
      const text = str(c.text, 2000)
      return taskId && text ? { kind: c.kind, taskId, text } : null
    }
    case 'group-create':
      return name ? { kind: c.kind, name, members: people(c.members) } : null
    case 'group-rename':
      return name ? { kind: c.kind, groupId, name } : null
    case 'group-add': {
      const members = people(c.members)
      return members.length ? { kind: c.kind, groupId, members } : null
    }
    case 'group-invite':
      return { kind: c.kind, groupId }
    case 'channel-create':
      return name ? { kind: c.kind, groupId, name: name.slice(0, 40), channelType: c.channelType === 'announcement' ? 'announcement' : 'text' } : null
    case 'channel-rename':
      return groupId && channelId && name ? { kind: c.kind, groupId, channelId, name: name.slice(0, 40) } : null
    case 'channel-delete':
      return groupId && channelId ? { kind: c.kind, groupId, channelId } : null
    case 'message': {
      const text = str(c.text, 2000)
      return text ? { kind: c.kind, groupId, channelId: groupId ? channelId : null, text } : null
    }
    case 'event': {
      const title = str(c.title, 60)
      const date = str(c.date, 10)
      const time = (v: unknown) => (/^\d{2}:\d{2}$/.test(str(v, 5)) ? str(v, 5) : '')
      if (!title || (date && !/^\d{4}-\d{2}-\d{2}$/.test(date))) return null
      return { kind: c.kind, title, date, start: time(c.start), end: time(c.end), location: str(c.location, 200), members: people(c.members) }
    }
  }
  return null
}

/* ---------------- Mô tả và kiểm tra đủ thông tin ---------------- */

/** Tra tên để mô tả lệnh; trả undefined nếu không còn */
export interface AppLookup {
  task: (id: string) => Task | undefined
  groupName: (id: string | null) => string | undefined
  channelName: (groupId: string | null, channelId: string | null) => string | undefined
}

export function subtaskTitles(c: { taskId: string; subtaskIds: string[] }, at: AppLookup): string[] {
  const subs = at.task(c.taskId)?.subtasks ?? []
  return c.subtaskIds.flatMap((id) => subs.find((s) => s.id === id)?.title ?? [])
}

/** Đủ thông tin để chạy chưa (mở nút Xác nhận) */
export function appReady(c: AppCommand, at: AppLookup): boolean {
  switch (c.kind) {
    case 'subtasks':
      return !!at.task(c.taskId) && c.items.some((i) => i.trim())
    case 'subtask-update':
      return subtaskTitles(c, at).length > 0 && (c.title === undefined || !!c.title.trim())
    case 'subtask-delete':
      return subtaskTitles(c, at).length > 0
    case 'comment':
      return !!at.task(c.taskId) && !!c.text.trim()
    case 'group-create':
      return !!c.name.trim()
    case 'group-rename':
    case 'channel-create':
      return !!at.groupName(c.groupId) && !!c.name.trim()
    case 'group-add':
      return !!at.groupName(c.groupId) && c.members.length > 0
    case 'group-invite':
      return !!at.groupName(c.groupId)
    case 'channel-rename':
      return !!at.channelName(c.groupId, c.channelId) && !!c.name.trim()
    case 'channel-delete':
      return !!at.channelName(c.groupId, c.channelId)
    case 'message':
      return !!at.channelName(c.groupId, c.channelId) && !!c.text.trim()
    case 'event':
      return !!c.title.trim() && !!c.date && !!c.start && !!c.end && c.end > c.start
  }
}

const names = (list: PersonRef[]) => list.map((p) => p.name).join(', ')

/** Câu mô tả lệnh, hiện trên thẻ */
export function describeApp(c: AppCommand, at: AppLookup): string {
  const task = 'taskId' in c ? `"${at.task(c.taskId)?.title ?? 'việc đã xoá'}"` : ''
  const group = 'groupId' in c ? (at.groupName(c.groupId) ? `nhóm ${at.groupName(c.groupId)}` : 'nhóm bạn chọn') : ''
  const channel = 'channelId' in c ? (at.channelName(c.groupId, c.channelId) ?? 'bạn chọn') : ''
  switch (c.kind) {
    case 'subtasks':
      return `Thêm ${c.items.length} việc con vào ${task}: ${c.items.join('; ')}.`
    case 'subtask-update':
      return c.title !== undefined
        ? `Đổi tên việc con "${subtaskTitles(c, at)[0] ?? ''}" của ${task} thành "${c.title}".`
        : `Đánh dấu ${c.done ? 'xong' : 'chưa xong'} việc con của ${task}: ${subtaskTitles(c, at).join('; ')}.`
    case 'subtask-delete':
      return `Xoá việc con của ${task}: ${subtaskTitles(c, at).join('; ')}.`
    case 'comment':
      return `Bình luận vào ${task}: "${c.text}".`
    case 'group-create':
      return `Tạo nhóm "${c.name}"${c.members.length ? ` cùng ${names(c.members)}` : ', chưa mời ai'}.`
    case 'group-rename':
      return `Đổi tên ${group} thành "${c.name}".`
    case 'group-add':
      return `Thêm ${names(c.members)} vào ${group}.`
    case 'group-invite':
      return `Tạo link mời vào ${group}, dùng được trong 7 ngày.`
    case 'channel-create':
      return `Tạo kênh ${c.channelType === 'announcement' ? 'thông báo ' : ''}"${c.name}" trong ${group}.`
    case 'channel-rename':
      return `Đổi tên kênh ${channel} trong ${group} thành "${c.name}".`
    case 'channel-delete':
      return `Xoá kênh ${channel} trong ${group}.`
    case 'message':
      return `Gửi vào kênh ${channel} của ${group}: "${c.text}".`
    case 'event':
      return `Tạo sự kiện "${c.title}"${c.date ? ` ngày ${dueText(c.date)}` : ''}${c.start ? `, ${c.start}–${c.end}` : ''}${c.location ? ` tại ${c.location}` : ''}${c.members.length ? `, mời ${names(c.members)}` : ''}.`
  }
}
