import { useTasks } from '../tasks/taskStore'
import { buildInviteUrl, useGroups } from '../groups/useGroups'
import { subtaskTitles, type AppCommand, type AppLookup } from './appActions'

/* =============================================================
 * Chạy lệnh người dùng đã xác nhận trên thẻ. Gọi đúng các hàm mà giao diện dùng khi làm tay,
 * nên quyền hạn, báo lỗi và cập nhật màn hình giống hệt; máy chủ vẫn kiểm tra quyền.
 * ============================================================= */

export interface AppResult {
  ok: boolean
  note: string
  /** Lệnh còn lại khi mới xong một phần, để bấm lại không làm trùng */
  rest?: AppCommand
  /** Mở thẳng nhóm / kênh vừa tạo */
  open?: { groupId: string; channelId?: string }
}

/** Link mời dùng được 7 ngày, như mặc định của hộp Mời vào nhóm */
const INVITE_HOURS = 168

const failed = (note: string): AppResult => ({ ok: false, note })

/** Làm lần lượt từng mục (máy chủ xét phiên bản của việc), dừng ở mục đầu tiên bị lỗi. */
export async function addSubtasks(
  store: ReturnType<typeof useTasks>,
  taskId: string,
  items: string[],
): Promise<{ left: string[]; error: string }> {
  for (const [i, title] of items.entries()) {
    const r = await store.addSubtaskRemote(taskId, title)
    if (!r.ok) return { left: items.slice(i), error: r.error }
  }
  return { left: [], error: '' }
}

export async function runAppCommand(c: AppCommand, at: AppLookup): Promise<AppResult> {
  const store = useTasks()
  const groups = useGroups()
  switch (c.kind) {
    case 'subtasks': {
      const items = c.items.map((i) => i.trim()).filter(Boolean)
      const { left, error } = await addSubtasks(store, c.taskId, items)
      const name = `"${at.task(c.taskId)?.title ?? 'công việc'}"`
      if (!left.length) return { ok: true, note: `Đã thêm ${items.length} việc con vào ${name}.` }
      const done = items.length - left.length
      return { ok: false, note: `${done ? `Đã thêm ${done} việc con; còn ${left.length} việc chưa thêm được: ` : ''}${error}`, rest: { ...c, items: left } }
    }
    case 'subtask-update':
    case 'subtask-delete': {
      const titles = subtaskTitles(c, at)
      // Không còn việc con nào khớp: nói thật, không báo "đã xong"
      if (!titles.length) return { ok: false, note: 'Việc con này không còn nữa, có thể ai đó vừa xoá.' }
      const left = [...c.subtaskIds]
      for (const id of c.subtaskIds) {
        const sub = at.task(c.taskId)?.subtasks.find((s) => s.id === id)
        // Ai đó vừa xoá, hoặc đã ở đúng trạng thái (nút trên máy chủ là đảo trạng thái): bỏ qua
        const skip = !sub || (c.kind === 'subtask-update' && c.title === undefined && sub.done === c.done)
        if (!skip) {
          const r = c.kind === 'subtask-delete' ? await store.removeSubtaskRemote(c.taskId, id)
            : c.title !== undefined ? await store.renameSubtaskRemote(c.taskId, id, c.title.trim())
              : await store.toggleSubtaskRemote(c.taskId, id)
          if (!r.ok) return { ok: false, note: r.error, rest: { ...c, subtaskIds: left } }
        }
        left.shift()
      }
      const list = titles.join('; ')
      return {
        ok: true,
        note: c.kind === 'subtask-delete' ? `Đã xoá việc con: ${list}.`
          : c.title !== undefined ? `Đã đổi tên việc con thành "${c.title.trim()}".`
            : `Đã đánh dấu ${c.done ? 'xong' : 'chưa xong'}: ${list}.`,
      }
    }
    case 'comment': {
      const r = await store.addCommentRemote(c.taskId, c.text.trim())
      return r.ok ? { ok: true, note: `Đã bình luận vào "${r.value.title}".` } : failed(r.error)
    }
    case 'group-create': {
      const r = await groups.createFromForm({ name: c.name.trim(), memberIds: c.members.map((m) => m.id), template: 'project', isPublic: false })
      if (!r.ok) return failed(r.error)
      const who = c.members.length ? ` cùng ${c.members.map((m) => m.name).join(', ')}` : ''
      return { ok: true, note: `Đã tạo nhóm "${r.value.name}"${who}.`, open: { groupId: r.value.id } }
    }
    case 'group-rename': {
      const g = c.groupId ? groups.group(c.groupId) : undefined
      if (!g) return failed('Không tìm thấy nhóm.')
      const r = await groups.saveGroupInfo(g.id, { name: c.name.trim(), description: g.description, color: g.color, isPublic: !!g.isPublic })
      return r.ok ? { ok: true, note: `Đã đổi tên nhóm thành "${r.value.name}".`, open: { groupId: g.id } } : failed(r.error)
    }
    case 'group-add': {
      if (!c.groupId) return failed('Hãy chọn nhóm.')
      const r = await groups.addMembersFromForm(c.groupId, c.members.map((m) => m.id))
      return r.ok
        ? { ok: true, note: `Đã thêm ${c.members.map((m) => m.name).join(', ')} vào nhóm ${at.groupName(c.groupId)}.`, open: { groupId: c.groupId } }
        : failed(r.error)
    }
    case 'group-invite': {
      if (!c.groupId) return failed('Hãy chọn nhóm.')
      const r = await groups.createInviteFromForm(c.groupId, { hours: INVITE_HOURS, maxUses: null })
      return r.ok ? { ok: true, note: `Link mời vào nhóm ${at.groupName(c.groupId)} (dùng được 7 ngày): ${buildInviteUrl(r.value)}` } : failed(r.error)
    }
    case 'channel-create': {
      if (!c.groupId) return failed('Hãy chọn nhóm.')
      const g = groups.group(c.groupId)
      // Xếp cạnh các kênh cùng loại, không để rơi ra ngoài danh mục
      const categoryId = g?.channels.find((x) => x.type === c.channelType)?.categoryId ?? null
      const r = await groups.createChannelFromForm(c.groupId, { name: c.name.trim(), type: c.channelType, categoryId })
      return r.ok
        ? { ok: true, note: `Đã tạo kênh ${r.value.name} trong nhóm ${at.groupName(c.groupId)}.`, open: { groupId: c.groupId, channelId: r.value.id } }
        : failed(r.error)
    }
    case 'channel-rename': {
      const r = await groups.updateChannelFromForm(c.groupId, c.channelId, { name: c.name.trim() })
      return r.ok ? { ok: true, note: `Đã đổi tên kênh thành ${r.value.name}.`, open: { groupId: c.groupId, channelId: c.channelId } } : failed(r.error)
    }
    case 'channel-delete': {
      const name = at.channelName(c.groupId, c.channelId)
      const r = await groups.deleteChannelFromForm(c.groupId, c.channelId)
      return r.ok ? { ok: true, note: `Đã xoá kênh ${name}.` } : failed(r.error)
    }
    case 'message': {
      if (!c.groupId || !c.channelId) return failed('Hãy chọn kênh.')
      const r = await groups.sendFromComposer(c.groupId, c.channelId, c.text.trim())
      return r.ok
        ? { ok: true, note: `Đã gửi vào kênh ${at.channelName(c.groupId, c.channelId)}.`, open: { groupId: c.groupId, channelId: c.channelId } }
        : failed(r.error)
    }
    case 'event': {
      // Chỉ nạp Lịch khi cần: mở kho Lịch là tải hết sự kiện
      const { useCalendar } = await import('../calendar/useCalendar')
      const r = await useCalendar().createEventFromForm(
        { title: c.title.trim(), date: c.date, start: c.start, end: c.end, location: c.location.trim(), memberIds: c.members.map((m) => m.id) },
        false,
      )
      return r.ok ? { ok: true, note: `Đã tạo sự kiện "${r.value.event.title}" trong Lịch.` } : failed(r.error)
    }
  }
}
