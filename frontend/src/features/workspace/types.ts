export type TaskStatus = 'todo' | 'doing' | 'review' | 'done'
export type TaskPriority = 'high' | 'medium' | 'low'

export interface Project {
  id: string
  name: string
  /** Màu nhận diện dự án (chấm tròn ở sidebar, ô mã trên bảng công việc) */
  color: string
  /** Mã ngắn hiển thị trong ô màu, vd. "RS" */
  code: string
  /** Nhóm (mục Nhóm) gắn với dự án — để mở kênh trao đổi */
  groupId: string | null
}

export interface Subtask {
  id: string
  title: string
  done: boolean
  assigneeId?: string | null
}

export interface TaskComment {
  id: string
  authorId: string
  /** ISO timestamp */
  at: string
  text: string
}

export type TaskActivityKind =
  | 'created'
  | 'status'
  | 'assignee'
  | 'reviewer'
  | 'priority'
  | 'due'
  | 'project'
  | 'title'
  | 'subtask-add'
  | 'subtask-done'
  | 'approved'
  | 'changes'

/** Lịch sử thay đổi — lưu dạng có cấu trúc, giao diện tự dựng câu. */
export interface TaskActivity {
  id: string
  actorId: string
  at: string
  kind: TaskActivityKind
  value?: string | null
}

export type AiFeasibility = 'high' | 'medium' | 'low'

/** Kết quả AI phân tích một công việc (gợi ý, chỉ mang tính tham khảo). */
export interface TaskAi {
  /** Số giờ làm việc ước lượng */
  estimatedHours: number
  feasibility: AiFeasibility
  reason: string
  steps: string[]
  /** Tên model đã dùng, vd. openai/gpt-oss-120b */
  model: string
  /** ISO timestamp lúc phân tích */
  at: string
  /** Khó khăn có thể gặp và cách xử lý; fromData = code tính từ dữ liệu thật (hạn, khối lượng việc), không phải AI đoán */
  solutions?: { problem: string; solution: string; fromData: boolean }[]
  /** Tên/mô tả việc đã đổi sau lần phân tích này (AI sẽ tự phân tích lại) */
  outdated?: boolean
}

export interface Task {
  /** Phiên bản do API cấp cho công việc nhóm. */
  version?: number
  id: string
  /** Số thứ tự hiển thị dạng TF-<key> */
  key: number
  title: string
  description: string
  projectId: string
  status: TaskStatus
  priority: TaskPriority
  /** Ngày hạn dạng YYYY-MM-DD */
  due: string
  /** Giờ bắt đầu dạng HH:mm (nếu có) */
  time?: string
  labels: string[]
  assigneeId: string | null
  reviewerId: string | null
  subtasks: Subtask[]
  comments: TaskComment[]
  activity: TaskActivity[]
  createdAt: string
  /** Thời điểm chuyển sang Hoàn tất */
  completedAt: string | null
  /** Thứ tự trong cột trạng thái (kéo thả) */
  order: number
  /** Kết quả AI phân tích gần nhất, nếu đã từng bấm "AI phân tích" */
  ai?: TaskAi | null
}

export type NotificationKind = 'task' | 'comment' | 'mention' | 'due_reminder' | 'calendar'

export interface AppNotification {
  id: string
  kind?: NotificationKind
  title: string
  body: string
  /** ISO timestamp */
  at: string
  read: boolean
  projectId?: string | null
  projectName?: string | null
  channelId?: string | null
  messageId?: string | null
  taskId?: string | null
  eventId?: string | null
  eventDate?: string | null
}

export interface ProfileData {
  displayName: string
  jobTitle: string
  timezone: string
  /** Ảnh đại diện đã thu nhỏ, dạng data URL */
  avatar: string | null
}

export type ThemeMode = 'dark' | 'light'

export interface NotificationPrefs {
  taskReminders: boolean
  mentions: boolean
}

export interface Preferences {
  theme: ThemeMode
  accent: string
  notifications: NotificationPrefs
}
