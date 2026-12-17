import { computed, ref, watch } from 'vue'
import { useAuth } from '@/features/auth/composables/useAuth'
import { ApiError } from '@/features/auth/services/api'
import {
  createCalendarEvent,
  createGroupForCalendarEvent,
  deleteCalendarEvent,
  getCalendarEvents,
  shareCalendarEvent,
  updateCalendarEvent,
  type CalendarEventDto,
} from '@/services/CalendarService'
import { chatRealtime } from '@/services/ChatRealtimeService'
import { loadJSON, saveJSON } from '../composables/storage'
import { useProfile } from '../composables/useProfile'
import { isoDay, uid } from '../groups/data'
import { useGroups, type ActionResult } from '../groups/useGroups'
import { eventDisplayInTimezone, safeTimezone, todayInTimezone, zonedLocalToUtcIso } from './timezone'

/* =============================================================
 * Lịch: tài khoản thật đồng bộ qua API /api/calendar/events và SignalR;
 * Khách và unit test giữ dữ liệu mẫu trong localStorage.
 * ============================================================= */

export interface CalendarEvent {
  id: string
  title: string
  /** YYYY-MM-DD (theo múi giờ người xem) */
  date: string
  /** HH:mm (theo múi giờ người xem) */
  start: string
  /** HH:mm (theo múi giờ người xem) */
  end: string
  color: string
  description: string
  location: string
  memberIds: string[]
  /** Nhóm liên kết hiển thị được với người dùng hiện tại */
  groupId: string | null
  /** Mốc UTC ISO từ máy chủ */
  startAt?: string
  endAt?: string
  /** Múi giờ gốc của sự kiện */
  timezone?: string
  endDate?: string
  crossesMidnight?: boolean
  createdBy?: string
  createdByName?: string
  canEdit?: boolean
  hasLinkedGroup?: boolean
}

export interface EventInput {
  title: string
  date: string
  start: string
  end: string
  timezone?: string
  color?: string
  description?: string
  location?: string
  memberIds: string[]
}

export const EVENT_COLORS = ['#7060fa', '#38bdf8', '#f28fc0', '#4fd1a5', '#f5b65b', '#ff8a65']

function seedEvents(): CalendarEvent[] {
  return [
    {
      id: 'ev-pricing',
      title: 'Họp chốt bảng giá',
      date: isoDay(1),
      start: '10:00',
      end: '11:00',
      color: '#7060fa',
      description: 'Chốt 3 gói giá trước khi ra mắt.',
      location: 'Phòng họp',
      memberIds: ['anh-minh', 'mai-phuong', 'huy-nguyen'],
      groupId: 'g-launch',
    },
    {
      id: 'ev-review',
      title: 'Review thiết kế màn hình nhóm',
      date: isoDay(2),
      start: '14:00',
      end: '15:30',
      color: '#38bdf8',
      description: '',
      location: 'Online',
      memberIds: ['thao-linh', 'lan-anh'],
      groupId: 'g-design',
    },
    {
      id: 'ev-nt106',
      title: 'Nộp báo cáo giữa kỳ NT106',
      date: isoDay(4),
      start: '08:00',
      end: '09:00',
      color: '#f28fc0',
      description: '',
      location: 'UIT',
      memberIds: ['anh-minh', 'huy-nguyen', 'minh-khoa'],
      groupId: 'g-nt106',
    },
    {
      id: 'ev-gym',
      title: 'Tập luyện',
      date: isoDay(0),
      start: '18:00',
      end: '19:00',
      color: '#4fd1a5',
      description: '',
      location: '',
      memberIds: [],
      groupId: null,
    },
  ]
}

const rawEvents = ref<CalendarEvent[]>([])
const loading = ref(false)
const notice = ref('')
let loadedFor: string | null = null
let localOnly = true
let session = new AbortController()
let loadVersion = 0
let realtimeBound = false

const meId = computed(() => useAuth().user.value?.id ?? 'guest')
const key = (id: string) => `taskflow:calendar:${id}`

function toCalendarEvent(dto: CalendarEventDto, viewerTimezone: string): CalendarEvent {
  const display = eventDisplayInTimezone(
    { startAt: dto.startAt, endAt: dto.endAt, date: '', start: '', end: '' },
    viewerTimezone,
  )
  return {
    id: String(dto.eventId),
    title: dto.title,
    date: display.date,
    start: display.start,
    end: display.end,
    endDate: display.endDate,
    crossesMidnight: display.crossesMidnight,
    startAt: dto.startAt,
    endAt: dto.endAt,
    timezone: dto.timezone,
    color: dto.color,
    description: dto.description ?? '',
    location: dto.location ?? '',
    memberIds: dto.members.map((m) => m.userId),
    groupId: dto.projectId != null ? String(dto.projectId) : null,
    hasLinkedGroup: dto.hasLinkedProject,
    createdBy: dto.createdByUserId,
    createdByName: dto.createdByUsername,
    canEdit: dto.canEdit,
  }
}

function registerDtoPeople(dtos: CalendarEventDto[]): void {
  const groups = useGroups()
  const people: { userId: string; username: string }[] = []
  for (const dto of dtos) {
    if (dto.createdByUserId && dto.createdByUsername) {
      people.push({ userId: dto.createdByUserId, username: dto.createdByUsername })
    }
    for (const m of dto.members) {
      people.push({ userId: m.userId, username: m.username })
    }
  }
  if (people.length) groups.registerPeople(people)
}

async function fetchRemoteEvents(request: number, signal: AbortSignal): Promise<void> {
  loading.value = true
  notice.value = ''
  try {
    const dtos = await getCalendarEvents(undefined, signal)
    if (signal.aborted || request !== loadVersion || localOnly) return
    registerDtoPeople(dtos)
    const tz = safeTimezone(useProfile().profile.value.timezone)
    rawEvents.value = dtos.map((d) => toCalendarEvent(d, tz))
  } catch (err) {
    if (signal.aborted || request !== loadVersion || localOnly) return
    if (err instanceof ApiError && err.status === 401) {
      notice.value = 'Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại.'
    } else {
      notice.value = 'Không tải được lịch từ máy chủ. Nhấn F5 để thử lại.'
    }
  } finally {
    if (!signal.aborted && request === loadVersion) {
      loading.value = false
    }
  }
}

function bindRealtime(): void {
  if (realtimeBound) return
  realtimeBound = true
  chatRealtime.on((ev) => {
    if (localOnly) return
    if (ev.type === 'CalendarUpdated' || ev.type === 'Reconnected') {
      void fetchRemoteEvents(loadVersion, session.signal)
    }
  })
}

function load(id: string, demo = false): void {
  if (loadedFor === id && !(demo && !localOnly)) return
  loadedFor = id
  session.abort()
  session = new AbortController()
  const request = ++loadVersion

  localOnly = demo || id === 'guest' || useAuth().isGuest.value
  notice.value = ''

  if (localOnly) {
    loading.value = false
    const stored = loadJSON<CalendarEvent[] | null>(key(id), null)
    rawEvents.value = Array.isArray(stored) ? stored : seedEvents()
    return
  }

  bindRealtime()
  rawEvents.value = []
  void fetchRemoteEvents(request, session.signal)
}

function commit(): void {
  if (localOnly && loadedFor) saveJSON(key(loadedFor), rawEvents.value)
}

watch(meId, (id) => load(id), { immediate: true, flush: 'sync' })

function validate(input: EventInput): string | null {
  if (!input.title.trim()) return 'Vui lòng nhập tên sự kiện.'
  if (input.title.trim().length > 60) return 'Tên sự kiện tối đa 60 ký tự.'
  if (!/^\d{4}-\d{2}-\d{2}$/.test(input.date)) return 'Ngày không hợp lệ.'
  if (!/^\d{2}:\d{2}$/.test(input.start) || !/^\d{2}:\d{2}$/.test(input.end)) return 'Giờ không hợp lệ.'
  if (input.end <= input.start) return 'Giờ kết thúc phải sau giờ bắt đầu.'
  return null
}

function apiErrorText(error: unknown, fallback: string): string {
  if (error instanceof ApiError) {
    if (error.status === 401) return 'Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại.'
    if ([400, 403, 404, 409].includes(error.status)) return error.message || fallback
  }
  return fallback
}

export function useCalendar() {
  load(meId.value)
  const groups = useGroups()
  const { profile } = useProfile()

  const timezone = computed(() => safeTimezone(profile.value.timezone))
  const today = computed(() => todayInTimezone(timezone.value))

  const events = computed<CalendarEvent[]>(() => {
    const tz = timezone.value
    return rawEvents.value
      .map((ev) => {
        if (!ev.startAt || !ev.endAt) return ev
        const display = eventDisplayInTimezone(ev, tz)
        return {
          ...ev,
          date: display.date,
          start: display.start,
          end: display.end,
          endDate: display.endDate,
          crossesMidnight: display.crossesMidnight,
        }
      })
      .sort((a, b) => a.date.localeCompare(b.date) || a.start.localeCompare(b.start) || a.id.localeCompare(b.id))
  })

  function eventsOn(date: string): CalendarEvent[] {
    return events.value.filter((e) => e.date === date)
  }

  /** Sự kiện sắp tới (từ hôm nay) của một nhóm. */
  function upcomingForGroup(groupId: string): CalendarEvent[] {
    const t = today.value
    return events.value.filter((e) => e.groupId === groupId && e.date >= t)
  }

  async function refreshEvents(): Promise<void> {
    if (localOnly) return
    await fetchRemoteEvents(loadVersion, session.signal)
  }

  function upsertEventDto(dto: CalendarEventDto): CalendarEvent {
    registerDtoPeople([dto])
    const mapped = toCalendarEvent(dto, timezone.value)
    const idx = rawEvents.value.findIndex((e) => e.id === mapped.id)
    if (idx === -1) rawEvents.value.push(mapped)
    else rawEvents.value[idx] = mapped
    return mapped
  }

  /**
   * Tạo sự kiện (chế độ cục bộ / Khách / test).
   */
  function createEvent(
    input: EventInput,
    withGroup: boolean,
  ): ActionResult<{ event: CalendarEvent; groupId: string | null }> {
    const error = validate(input)
    if (error) return { ok: false, error }
    const event: CalendarEvent = {
      id: uid('ev'),
      title: input.title.trim(),
      date: input.date,
      start: input.start,
      end: input.end,
      color: input.color ?? EVENT_COLORS[0],
      description: input.description?.trim() ?? '',
      location: input.location?.trim() ?? '',
      memberIds: [...new Set(input.memberIds)],
      groupId: null,
    }
    if (withGroup) {
      const created = groups.createGroup({
        name: event.title,
        memberIds: event.memberIds,
        color: event.color,
        description: event.description || `Nhóm cho sự kiện ngày ${event.date.split('-').reverse().join('/')}.`,
        eventId: event.id,
        joinedVia: 'calendar',
        template: 'project',
      })
      if (!created.ok) return created
      event.groupId = created.value.id
      groups.postEventCard(created.value.id, event)
    }
    rawEvents.value.push(event)
    commit()
    return { ok: true, value: { event, groupId: event.groupId } }
  }

  async function createEventFromForm(
    input: EventInput,
    withGroup: boolean,
  ): Promise<ActionResult<{ event: CalendarEvent; groupId: string | null }>> {
    if (localOnly) return createEvent(input, withGroup)
    const error = validate(input)
    if (error) return { ok: false, error }

    const tz = safeTimezone(input.timezone ?? timezone.value)
    const request = loadVersion
    try {
      const res = await createCalendarEvent({
        title: input.title.trim(),
        startAt: zonedLocalToUtcIso(input.date, input.start, tz),
        endAt: zonedLocalToUtcIso(input.date, input.end, tz),
        timezone: tz,
        color: input.color ?? EVENT_COLORS[0],
        description: input.description?.trim() ?? '',
        location: input.location?.trim() ?? '',
        memberIds: [...new Set(input.memberIds)],
        createGroup: withGroup && input.memberIds.length > 0,
      })
      if (request !== loadVersion) return { ok: false, error: 'Phiên đã thay đổi.' }
      const event = upsertEventDto(res.event)
      if (event.groupId) {
        await groups.refreshGroup(event.groupId)
        chatRealtime.invoke('JoinProject', Number(event.groupId))
      }
      return { ok: true, value: { event, groupId: event.groupId } }
    } catch (err) {
      return { ok: false, error: apiErrorText(err, 'Không tạo được sự kiện.') }
    }
  }

  /** Cập nhật sự kiện (chế độ cục bộ / Khách / test). */
  function updateEvent(id: string, input: EventInput): ActionResult<CalendarEvent> {
    const event = rawEvents.value.find((e) => e.id === id)
    if (!event) return { ok: false, error: 'Không tìm thấy sự kiện.' }
    const error = validate(input)
    if (error) return { ok: false, error }
    const added = input.memberIds.filter((m) => !event.memberIds.includes(m))
    Object.assign(event, {
      title: input.title.trim(),
      date: input.date,
      start: input.start,
      end: input.end,
      color: input.color ?? event.color,
      description: input.description?.trim() ?? event.description,
      location: input.location?.trim() ?? event.location,
      memberIds: [...new Set(input.memberIds)],
    })
    if (event.groupId && added.length && groups.group(event.groupId)) {
      groups.addMembers(event.groupId, added, 'calendar')
    }
    commit()
    return { ok: true, value: event }
  }

  async function updateEventFromForm(
    id: string,
    input: EventInput,
  ): Promise<ActionResult<{ event: CalendarEvent; groupSyncMessage?: string | null; addedToGroup?: number }>> {
    if (localOnly) {
      const r = updateEvent(id, input)
      return r.ok ? { ok: true, value: { event: r.value } } : r
    }
    const existing = rawEvents.value.find((e) => e.id === id)
    if (!existing || !/^\d+$/.test(id)) return { ok: false, error: 'Không tìm thấy sự kiện.' }
    const error = validate(input)
    if (error) return { ok: false, error }

    const tz = safeTimezone(input.timezone ?? existing.timezone ?? timezone.value)
    const request = loadVersion
    try {
      const res = await updateCalendarEvent(Number(id), {
        title: input.title.trim(),
        startAt: zonedLocalToUtcIso(input.date, input.start, tz),
        endAt: zonedLocalToUtcIso(input.date, input.end, tz),
        timezone: tz,
        color: input.color ?? existing.color,
        description: input.description?.trim() ?? existing.description,
        location: input.location?.trim() ?? existing.location,
        memberIds: [...new Set(input.memberIds)],
      })
      if (request !== loadVersion) return { ok: false, error: 'Phiên đã thay đổi.' }
      const event = upsertEventDto(res.event)
      if (res.addedToGroup > 0 && event.groupId) {
        await groups.refreshGroup(event.groupId)
      }
      return {
        ok: true,
        value: {
          event,
          addedToGroup: res.addedToGroup,
          groupSyncMessage: res.groupSyncMessage,
        },
      }
    } catch (err) {
      return { ok: false, error: apiErrorText(err, 'Không lưu được thay đổi sự kiện.') }
    }
  }

  /** Tạo nhóm cho một sự kiện đã có (chế độ cục bộ / Khách / test). */
  function createGroupForEvent(id: string): ActionResult<string> {
    const event = rawEvents.value.find((e) => e.id === id)
    if (!event) return { ok: false, error: 'Không tìm thấy sự kiện.' }
    if (event.groupId && groups.group(event.groupId)) return { ok: false, error: 'Sự kiện đã có nhóm.' }
    const created = groups.createGroup({
      name: event.title,
      memberIds: event.memberIds,
      color: event.color,
      description: event.description,
      eventId: event.id,
      joinedVia: 'calendar',
      template: 'project',
    })
    if (!created.ok) return created
    event.groupId = created.value.id
    groups.postEventCard(created.value.id, event)
    commit()
    return { ok: true, value: created.value.id }
  }

  async function createGroupForEventFromForm(id: string): Promise<ActionResult<string>> {
    if (localOnly) return createGroupForEvent(id)
    if (!/^\d+$/.test(id)) return { ok: false, error: 'Không tìm thấy sự kiện.' }

    const request = loadVersion
    try {
      const res = await createGroupForCalendarEvent(Number(id))
      if (request !== loadVersion) return { ok: false, error: 'Phiên đã thay đổi.' }
      upsertEventDto(res.event)
      const gid = String(res.projectId)
      await groups.refreshGroup(gid)
      chatRealtime.invoke('JoinProject', res.projectId)
      return { ok: true, value: gid }
    } catch (err) {
      return { ok: false, error: apiErrorText(err, 'Không tạo được nhóm cho sự kiện.') }
    }
  }

  async function shareEventToChatFromForm(
    id: string,
    channelId?: number,
    note?: string,
  ): Promise<ActionResult<{ channelId: number; channelName: string }>> {
    const event = events.value.find((e) => e.id === id)
    if (!event || !event.groupId) return { ok: false, error: 'Sự kiện chưa liên kết với nhóm.' }

    if (localOnly) {
      const g = groups.group(event.groupId)
      if (!g) return { ok: false, error: 'Không tìm thấy nhóm liên kết.' }
      groups.postEventCard(event.groupId, event)
      const ch = g.channels.find((c) => c.type !== 'voice')
      return { ok: true, value: { channelId: Number(ch?.id ?? 0), channelName: ch?.name ?? 'chung' } }
    }

    if (!/^\d+$/.test(id)) return { ok: false, error: 'Mã sự kiện không hợp lệ.' }
    try {
      const res = await shareCalendarEvent(Number(id), { channelId, note })
      return { ok: true, value: { channelId: res.channelId, channelName: res.channelName } }
    } catch (err) {
      return { ok: false, error: apiErrorText(err, 'Không chia sẻ được sự kiện vào chat.') }
    }
  }

  function deleteEvent(id: string): void {
    rawEvents.value = rawEvents.value.filter((e) => e.id !== id)
    commit()
  }

  async function deleteEventFromForm(id: string): Promise<ActionResult<null>> {
    if (localOnly) {
      deleteEvent(id)
      return { ok: true, value: null }
    }
    if (!/^\d+$/.test(id)) return { ok: false, error: 'Không tìm thấy sự kiện.' }

    const request = loadVersion
    try {
      await deleteCalendarEvent(Number(id))
      if (request !== loadVersion) return { ok: false, error: 'Phiên đã thay đổi.' }
      rawEvents.value = rawEvents.value.filter((e) => e.id !== id)
      return { ok: true, value: null }
    } catch (err) {
      return { ok: false, error: apiErrorText(err, 'Không xoá được sự kiện.') }
    }
  }

  return {
    events,
    loading,
    notice,
    timezone,
    today,
    eventsOn,
    upcomingForGroup,
    refreshEvents,
    createEvent,
    createEventFromForm,
    updateEvent,
    updateEventFromForm,
    createGroupForEvent,
    createGroupForEventFromForm,
    shareEventToChatFromForm,
    deleteEvent,
    deleteEventFromForm,
  }
}

/** Chỉ dùng cho kiểm thử. */
export function __resetCalendar(): void {
  loadedFor = null
  try {
    localStorage.removeItem(key(meId.value))
  } catch {
    /* bỏ qua */
  }
  load(meId.value, true)
}
