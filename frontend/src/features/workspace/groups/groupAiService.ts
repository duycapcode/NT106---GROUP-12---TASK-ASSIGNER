import { ApiError, apiFetch } from '@/features/auth/services/api'
import type { ChannelMessageDto } from '@/services/ProjectService'
import { STATUS_LABELS } from '../data/constants'
import { daysUntil, shortDate } from '../tasks/taskFormat'
import type { Task } from '../types'
import { todayISO } from '../utils/format'
import type { PlanItem } from './types'

/* =============================================================
 * Trợ lý AI trong kênh nhóm: gọi POST /api/ai/group (cần đăng nhập).
 * summary = tóm tắt kênh, plan = lập kế hoạch thành danh sách việc, ask = hỏi tự do,
 * message = phân tích một tin nhắn ("Hỏi AI về tin này").
 * ============================================================= */

/** fact: câu trả lời dữ kiện đã tính bằng code, bot chỉ đăng lại (không gọi AI) */
export type GroupAiMode = 'summary' | 'plan' | 'ask' | 'message'

export interface GroupAiLine {
  author: string
  text: string
  at: string
}

export interface GroupAiRequest {
  mode: GroupAiMode
  /** Tin vừa gửi, đã bỏ "@Trợ lý AI" */
  question: string
  topic?: string
  /** Tin nhắn cần phân tích (mode = message); messages là các tin trước nó */
  target?: GroupAiLine
  channelName: string
  /** Tin gần nhất trong kênh, cũ trước mới sau */
  messages: GroupAiLine[]
  /** Công việc đang mở, mỗi việc một dòng: chỉ nhóm cục bộ gửi (nhóm trên máy chủ thì máy chủ tự đọc từ DB) */
  tasks?: string
  /** Nhóm/kênh trên máy chủ: có thì backend lưu câu trả lời vào kênh dưới tên bot AI TaskFlow */
  projectId?: number
  channelId?: number
  /** Tin bot trả lời vào (hỏi AI về một tin) và luồng chứa câu hỏi */
  replyToId?: number
  threadParentId?: number
  /** Tin người dùng vừa gửi (mode = ask): máy chủ đọc chuỗi hỏi–đáp với bot từ đây, câu bot hỏi lại trả lời vào tin này */
  askedId?: number
}

export interface GroupAiReply {
  text: string
  plan: PlanItem[] | null
  /** Tin của bot đã lưu vào kênh (cả nhóm thấy); không có thì câu trả lời chỉ người hỏi thấy */
  saved?: ChannelMessageDto | null
}

export type GroupAiResponder = (req: GroupAiRequest) => Promise<GroupAiReply>

/** Số tin gần nhất gửi kèm. Model chạy CPU: gửi ít cho nhanh. */
export const CONTEXT_MESSAGES = 40
/** Số công việc tối đa gửi kèm câu hỏi tự do. */
export const CONTEXT_TASKS = 30

const PRIORITIES = new Set(['high', 'medium', 'low'])

export const askGroupAi: GroupAiResponder = async (req) => {
  const res = (await apiFetch('/ai/group', {
    method: 'POST',
    body: JSON.stringify({ ...req, today: todayISO() }),
  })) as { text: string; plan: { title: string; due: string; priority: string }[] | null; saved?: ChannelMessageDto | null }

  return {
    text: res.text,
    plan: res.plan?.length
      ? res.plan.map((p) => ({
          title: p.title,
          due: p.due,
          priority: (PRIORITIES.has(p.priority) ? p.priority : 'medium') as PlanItem['priority'],
        }))
      : null,
    saved: res.saved ?? null,
  }
}

/** Id tài khoản bot AI TaskFlow trên máy chủ (null nếu chưa cấu hình). */
export async function getAiBot(): Promise<string | null> {
  const res = (await apiFetch('/ai/bot')) as { userId: string | null }
  return res.userId ?? null
}

const PLAN_WORDS = /ke hoach|lap plan|plan|chia viec|phan cong/
const SUMMARY_WORDS = /tom tat|summary|tong ket/

/** Đoán người dùng muốn gì từ câu đã bỏ dấu. Kế hoạch ưu tiên hơn tóm tắt. */
export function detectMode(plain: string): GroupAiMode {
  if (PLAN_WORDS.test(plain)) return 'plan'
  if (SUMMARY_WORDS.test(plain)) return 'summary'
  return 'ask'
}

/** Mỗi việc một dòng, ghi sẵn tình trạng hạn bằng chữ để model nhỏ khỏi tự so ngày. */
export function tasksContext(tasks: Task[], nameOf: (id: string) => string, today = todayISO()): string {
  return tasks
    .filter((t) => t.status !== 'done')
    .sort((a, b) => a.due.localeCompare(b.due))
    .slice(0, CONTEXT_TASKS)
    .map((t) => {
      const d = daysUntil(t.due, today)
      const when = d < 0 ? `ĐÃ TRỄ ${-d} ngày` : d === 0 ? 'HẠN HÔM NAY' : `còn ${d} ngày`
      const who = t.assigneeId ? nameOf(t.assigneeId) : 'chưa giao'
      return `- TF-${t.key} | ${t.title.slice(0, 120)} | ${STATUS_LABELS[t.status]} | ${when} (hạn ${shortDate(t.due)}) | ${who}`
    })
    .join('\n')
}

/** Đổi lỗi thành câu người dùng đọc hiểu được. */
export function describeGroupAiError(e: unknown): string {
  const message = e instanceof Error ? e.message : String(e)
  if (/chưa đăng nhập/i.test(message)) return 'Cần đăng nhập tài khoản thật để dùng AI (chế độ Khách chưa dùng được).'
  if (e instanceof TypeError || /failed to fetch|networkerror/i.test(message))
    return 'Mình chưa kết nối được máy chủ, hãy kiểm tra backend đã chạy chưa.'
  const status = e instanceof ApiError ? e.status : Number(/API Error: (\d{3})/.exec(message)?.[1])
  switch (status) {
    case 401:
      return 'Phiên đăng nhập đã hết hạn, hãy đăng nhập lại.'
    case 403:
    case 404:
      return 'Bạn chưa dùng được Trợ lý AI trong kênh này (kênh tắt AI hoặc thiếu quyền).'
    case 409:
      return 'Mình đang trả lời yêu cầu trước của bạn, chờ chút nhé.'
    case 502:
      return 'AI trả lời sai định dạng, bạn thử nhắc lại nhé.'
    case 503:
      return 'Mình chưa kết nối được AI, hãy mở Ollama rồi thử lại.'
    default:
      return 'Mình chưa trả lời được lúc này.'
  }
}
