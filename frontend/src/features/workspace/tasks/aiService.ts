import { reactive } from 'vue'
import { apiFetch } from '@/features/auth/services/api'
import type { AiFeasibility, Task, TaskAi } from '../types'
import { todayISO } from '../utils/format'

/* =============================================================
 * Gọi backend để AI phân tích một công việc: giờ ước lượng, khả năng kịp hạn
 * và các bước gợi ý. Backend: POST /api/ai/analyze (cần đăng nhập Supabase).
 * ============================================================= */

/** Các việc đang chờ AI (theo id). Đặt ở module để đóng/mở lại ngăn chi tiết vẫn thấy đang chạy. */
export const analyzing = reactive(new Set<string>())

interface AnalyzeResponse {
  estimatedHours: number
  feasibility: AiFeasibility
  reason: string
  steps: string[]
  model: string
}

/** Số việc chưa xong của người được giao (không tính chính việc đang phân tích). */
export function openTasksOf(task: Task, all: Task[]): number {
  if (!task.assigneeId) return 0
  return all.filter((t) => t.id !== task.id && t.assigneeId === task.assigneeId && t.status !== 'done').length
}

export async function analyzeTask(task: Task, openTasks: number): Promise<TaskAi> {
  const res = (await apiFetch('/ai/analyze', {
    method: 'POST',
    body: JSON.stringify({
      title: task.title,
      description: task.description || null,
      dueDate: task.due,
      // Gửi ngày theo giờ máy người dùng để "còn mấy ngày" đúng múi giờ
      today: todayISO(),
      openTasks,
    }),
  })) as AnalyzeResponse

  return {
    estimatedHours: res.estimatedHours,
    feasibility: res.feasibility,
    reason: res.reason,
    steps: res.steps,
    model: res.model,
    at: new Date().toISOString(),
  }
}

/** Đổi lỗi kỹ thuật thành câu người dùng đọc hiểu được. */
export function describeAiError(e: unknown): string {
  const message = e instanceof Error ? e.message : String(e)

  if (/chưa đăng nhập/i.test(message))
    return 'Cần đăng nhập bằng tài khoản thật để dùng AI (chế độ Khách không dùng được).'
  if (e instanceof TypeError || /failed to fetch|networkerror/i.test(message))
    return 'Không kết nối được máy chủ. Hãy kiểm tra backend đã chạy chưa.'

  const status = Number(/API Error: (\d{3})/.exec(message)?.[1])
  switch (status) {
    case 401:
      return 'Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại.'
    case 400:
      return 'Việc này chưa đủ thông tin để AI phân tích. Hãy kiểm tra tên và hạn chót.'
    case 409:
      return 'AI đang phân tích một việc khác của bạn. Chờ xong rồi thử lại.'
    case 502:
      return 'AI trả lời sai định dạng. Hãy bấm phân tích lại.'
    case 503:
      return 'Không kết nối được AI. Hãy mở Ollama (hoặc kiểm tra dịch vụ AI) rồi thử lại.'
    default:
      return 'Không phân tích được lúc này. Hãy thử lại sau.'
  }
}
