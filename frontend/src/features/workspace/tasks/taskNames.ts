/* =============================================================
 * Mã TF-… chỉ dùng ngầm (link, tìm kiếm, soát câu trả lời của AI). Trên giao diện hiện tên việc.
 * Toàn hàm thuần để dễ test.
 * ============================================================= */

const MAX_NAME = 48

/** Tên việc trong ngoặc kép, để ghép vào câu thông báo: "Viết báo cáo" */
export function taskLabel(task: { title: string }): string {
  const t = task.title.trim()
  return `"${t.length > MAX_NAME ? `${t.slice(0, MAX_NAME - 1).trimEnd()}…` : t}"`
}

/** Độ dài phần nhắc lại tên việc ngay sau mã (" «Fix lỗi»", " Fix lỗi", ": Fix lỗi"), 0 nếu không có. */
export function repeatedTitle(rest: string, title: string): number {
  const m = /^\s*[:–·|-]?\s*[«"“(]?/.exec(rest)!
  const after = rest.slice(m[0].length)
  if (!title || !after.toLocaleLowerCase('vi').startsWith(title.toLocaleLowerCase('vi'))) return 0
  const tail = after.slice(title.length)
  if (/^[\p{L}\p{N}]/u.test(tail)) return 0
  return m[0].length + title.length + (/^[»"”)]/.test(tail) && /[«"“(]$/.test(m[0]) ? 1 : 0)
}

/** Thay mã TF-… trong câu bằng tên việc. Mã không còn trong danh sách thì ghi "một công việc". */
export function withoutCodes(text: string, titleOf: (key: number) => string | undefined): string {
  if (!/TF-\d/.test(text)) return text
  // "Sắp đến hạn · TF-30" (tên việc nằm ở dòng dưới), "TF-30 · Sửa lỗi" (tên việc liền sau)
  const s = text.replace(/\s*·\s*TF-\d+\s*$/, '').replace(/^TF-\d+\s*·\s*/, '')
  const re = /\bTF-(\d+)\b/g
  let out = ''
  let last = 0
  for (let m = re.exec(s); m; m = re.exec(s)) {
    const title = titleOf(Number(m[1]))
    const rest = s.slice(re.lastIndex)
    // Mã kèm sẵn tên trong ngoặc ("TF-9 «Tên cũ»"): giữ tên đó, chỉ bỏ mã
    const quoted = /^\s*(?=[«"“])/.exec(rest)
    out += s.slice(last, m.index)
    if (quoted) last = re.lastIndex + quoted[0].length
    else {
      const skip = title ? repeatedTitle(rest, title) : 0
      // Đầu dòng danh sách thì ghi tên trơn, giữa câu thì để trong ngoặc cho rõ
      out += !title ? 'một công việc' : /(^|\n)\s*[-•*]\s*$/.test(out) ? title : `«${title}»`
      last = re.lastIndex + skip
    }
  }
  return out + s.slice(last)
}
