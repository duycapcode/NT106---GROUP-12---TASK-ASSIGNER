/* =============================================================
 * Tiến độ của AI khi đang trả lời, để người hỏi thấy AI đang làm gì:
 * reading = đang đọc dữ liệu,
 * writing = đang viết (chữ hiện dần), checking = đang soát với dữ liệu thật,
 * retrying = câu đầu có chỗ không khớp dữ liệu nên đang viết lại.
 * ============================================================= */

export type AiStage = 'reading' | 'writing' | 'checking' | 'retrying'

export interface AiDraftState {
  stage: AiStage
  /** Date.now() lúc bắt đầu hỏi, để đếm giây */
  since: number
}

const LABELS: Record<AiStage, string> = {
  reading: 'Đang đọc dữ liệu…',
  writing: 'Đang viết…',
  checking: 'Đang soát với dữ liệu…',
  retrying: 'Có chỗ chưa khớp dữ liệu, đang viết lại…',
}

export const progressLabel = (stage: AiStage): string => LABELS[stage]

export function isAiStage(s: unknown): s is AiStage {
  return typeof s === 'string' && s in LABELS
}

/**
 * Bản nháp AI đang viết, để hiện cho người hỏi: bỏ dòng "HỎI LẠI:" (máy chủ sẽ viết lại thành câu hỏi đầy đủ)
 * và dấu markdown đậm mà câu trả lời cuối cũng bỏ.
 */
export function draftText(raw: string): string {
  return raw
    .replace(/^\s*HỎI LẠI:\s*/imu, '')
    .replace(/\*\*/g, '')
    .trimStart()
}

/** Câu máy chủ báo hết lượt có ghi phải chờ bao lâu ("… Chờ khoảng 41 giây …"); null nếu không phải câu đó. */
export const aiWaitText = (message: string): string | null =>
  /^(?:AI (?:đang|đã) hết lượt|Bạn hỏi AI hơi nhanh)/.test(message) ? message : null
