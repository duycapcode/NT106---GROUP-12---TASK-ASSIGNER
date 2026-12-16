import { computed, ref, watch } from 'vue'
import { useAuth } from '@/features/auth/composables/useAuth'
import type { IconName } from '@/shared/components/AppIcon.vue'
import { normalizeText } from '@/shared/utils/text'
import { loadJSON, saveJSON } from '../composables/storage'
import { useProfile } from '../composables/useProfile'
import { useWorkspace } from '../composables/useWorkspace'
import { ensureProject, projects, releaseProject, syncProject, syncTaskProjects } from '../tasks/taskStore'
import { ApiError } from '@/features/auth/services/api'
import { chatRealtime } from '@/services/ChatRealtimeService'
import { resolveAvatarUrl } from '@/services/UserService'
import {
  addProjectMembers,
  assignMemberRole,
  banProjectMember,
  createProject,
  createProjectCategory,
  createProjectChannel,
  createProjectInvite,
  createProjectRole,
  deleteChannelMessage,
  deleteProject,
  deleteProjectAvatar,
  deleteProjectChannel,
  deleteProjectRole,
  fetchChannelAttachmentBlob,
  getChannelMessages,
  getInvitePreview,
  getMyProjects,
  getProject,
  getProjectAuditLogs,
  getProjectBans,
  getProjectInvites,
  getPublicProjects,
  joinProjectInvite,
  joinPublicProject,
  kickProjectMember,
  leaveProject,
  markChannelReadApi,
  markProjectReadApi,
  moveProjectRole,
  postChannelMessage,
  postChannelMessageWithFiles,
  removeMemberRole,
  revokeProjectInvite,
  saveProjectSettings,
  setChannelMessagePin,
  toggleChannelMessageReaction,
  unbanProjectMember,
  updateChannelMessage,
  updateMemberNickname,
  updateMemberTimeout,
  updateProjectAutomod,
  updateProjectChannel,
  updateProjectMute,
  updateProjectRole,
  uploadProjectAvatar,
  type ChannelMessageDto,
  type InvitePreview,
  type ProjectDetail,
  type ProjectRoleDto,
  type ProjectSettings,
  type PublicProjectSummary,
} from '@/services/ProjectService'
import {
  askGroupAi,
  CONTEXT_MESSAGES,
  describeGroupAiError,
  detectMode,
  getAiBot,
  tasksContext,
  type GroupAiReply,
  type GroupAiResponder,
} from './groupAiService'
import {
  AI_BOT_ID,
  buildChannels,
  createSeed,
  defaultRoles,
  DISCOVER_GROUPS,
  GROUP_COLORS,
  isoDay,
  PEOPLE,
  uid,
  VOICE_SEED,
  type GroupsSeed,
} from './data'
import { FEATURES, VOICE_SOON_MESSAGE } from './features'
import type {
  Attachment,
  AuditEntry,
  Ban,
  Channel,
  CreateChannelInput,
  CreateGroupInput,
  Group,
  GroupMember,
  Invite,
  JoinMethod,
  Message,
  MessageEmbed,
  Permission,
  Person,
  PlanItem,
  PresenceStatus,
  Role,
  VoiceState,
} from './types'

/* =============================================================
 * Kho dữ liệu Nhóm (singleton theo module, lưu localStorage theo từng người dùng).
 * Khi có backend: thay các hàm bên dưới bằng lời gọi API, giữ nguyên chữ ký.
 * ============================================================= */

export function buildInviteUrl(code: string): string {
  if (!code) return ''
  const origin =
    typeof window !== 'undefined' && window.location?.origin && window.location.origin !== 'null'
      ? window.location.origin
      : 'https://taskflow.app'
  return `${origin}/invite/${code}`
}

type GroupsState = GroupsSeed

export type ActionResult<T = undefined> = { ok: true; value: T } | { ok: false; error: string }

const ok = <T>(value: T): ActionResult<T> => ({ ok: true, value })
const fail = (error: string): ActionResult<never> => ({ ok: false, error })

const state = ref<GroupsState>({ groups: [], messages: [], readState: {} })
const voice = ref<VoiceState | null>(null)
/** channelId → danh sách người đang nhập */
const typing = ref<Record<string, string[]>>({})

let loadedFor: string | null = null
let aiDelay = 900
/** Gọi AI thật (backend). null = chỉ dùng câu trả lời mẫu tại chỗ (dùng trong test). */
let aiResponder: GroupAiResponder | null = askGroupAi

const meId = computed(() => useAuth().user.value?.id ?? 'guest')
const storageKey = (id: string) => `taskflow:groups:${id}`

const groupNotice = ref('')
const loadingGroups = 'Đang tải nhóm…'
const apiPeople = new Map<string, Person>()
const peopleVersion = ref(0)
const presenceMap = ref<Record<string, PresenceStatus>>({})
const serverUnread = ref<Record<string, { count: number; mentions: number }>>({})
const loadedChannels = new Set<string>()
const typingTimers = new Map<string, ReturnType<typeof setTimeout>>()

/** Ghi nhớ người dùng lấy từ danh bạ thật để `person(id)` hiển thị đúng tên và ảnh. */
function registerPeople(
  users: { userId: string; username: string; jobTitle?: string; avatarUrl?: string | null }[],
): void {
  if (!users.length) return
  for (const u of users) {
    const existing = apiPeople.get(u.userId)
    const avatar = u.avatarUrl !== undefined ? resolveAvatarUrl(u.avatarUrl) : existing?.avatar ?? null
    const jobTitle = u.jobTitle !== undefined ? u.jobTitle : existing?.jobTitle
    apiPeople.set(u.userId, {
      id: u.userId,
      name: u.username,
      username: u.username,
      jobTitle,
      color: existing?.color ?? '#7060fa',
      status: presenceMap.value[u.userId] ?? existing?.status ?? 'offline',
      avatar,
    })
  }
  peopleVersion.value++
}
const pendingTexts = new Map<string, { signature: string; clientRequestId: string }>()
const leaving = ref(new Set<string>())
let leaveSession = new AbortController()
const deleting = ref(new Set<string>())
let deleteSession = new AbortController()
const addingMembers = ref(new Set<string>())
const revokingInvites = ref(new Set<string>())
const togglingMute = ref(new Set<string>())

let version = 0
let localOnly = false

function toApiMessage(row: ChannelMessageDto): Message {
  if (!apiPeople.has(row.authorId)) {
    apiPeople.set(row.authorId, {
      id: row.authorId,
      name: row.authorUsername,
      username: row.authorUsername,
      color: '#7060fa',
      status: presenceMap.value[row.authorId] ?? 'offline',
    })
  }
  return {
    id: String(row.messageId),
    channelId: String(row.channelId),
    authorId: row.authorId === aiBotUserId ? AI_BOT_ID : row.authorId,
    at: row.sendAt,
    text: row.content,
    replyToId: row.replyToId ? String(row.replyToId) : null,
    threadParentId: row.threadParentId ? String(row.threadParentId) : null,
    reactions: (row.reactions ?? []).map((r) => ({ emoji: r.emoji, userIds: [...r.userIds] })),
    attachments: (row.attachments ?? []).map((a) => ({
      id: String(a.attachmentId),
      name: a.name,
      size: a.size,
      kind: a.kind,
      contentType: a.contentType,
    })),
    pinned: !!row.pinned,
    edited: !!row.edited,
    embed: row.embed ?? null,
  }
}

function clearTypingUser(channelId: string, userId: string): void {
  const key = `${channelId}:${userId}`
  const timer = typingTimers.get(key)
  if (timer) {
    clearTimeout(timer)
    typingTimers.delete(key)
  }
  const current = typing.value[channelId]
  if (current?.includes(userId)) {
    typing.value = { ...typing.value, [channelId]: current.filter((x) => x !== userId) }
  }
}

function setTypingUser(channelId: string, userId: string, isTyping: boolean): void {
  if (!isTyping) {
    clearTypingUser(channelId, userId)
    return
  }
  const current = typing.value[channelId] ?? []
  if (!current.includes(userId)) {
    typing.value = { ...typing.value, [channelId]: [...current, userId] }
  }
  const key = `${channelId}:${userId}`
  const prev = typingTimers.get(key)
  if (prev) clearTimeout(prev)
  typingTimers.set(
    key,
    setTimeout(() => {
      typingTimers.delete(key)
      clearTypingUser(channelId, userId)
    }, 6_000),
  )
}

function syncProjectMeta(detail: ProjectDetail): void {
  if (detail.onlineUserIds) {
    for (const uid of detail.onlineUserIds) {
      presenceMap.value[uid] = 'online'
    }
  }
  if (detail.readStates) {
    for (const [cid, ts] of Object.entries(detail.readStates)) {
      if ((state.value.readState[cid] ?? '') < ts) state.value.readState[cid] = ts
    }
  }
  if (detail.unreadCounts) {
    for (const u of detail.unreadCounts) {
      const cid = String(u.channelId)
      if (!loadedChannels.has(cid)) {
        serverUnread.value[cid] = { count: u.count, mentions: u.mentions }
      }
    }
  }
}

function toRole(r: ProjectRoleDto): Role {
  return {
    id: String(r.roleId),
    name: r.name,
    color: r.color,
    permissions: [...r.permissions],
    hoist: r.hoist,
    mentionable: r.mentionable,
    isDefault: r.isDefault,
    managed: r.isManaged,
  }
}

function toJoinMethod(raw: string | null | undefined, isOwner: boolean): JoinMethod {
  if (raw === 'owner' || raw === 'invite' || raw === 'calendar' || raw === 'added' || raw === 'code') return raw
  return isOwner ? 'owner' : 'added'
}

function toGroup(p: ProjectDetail, previous?: Group): Group {
  const id = String(p.projectId)
  const roles = p.roles?.length ? p.roles.map(toRole) : defaultRoles(id)
  const ownerId = p.ownerId ?? p.members.find(m => m.role === 'owner')?.userId ?? ''

  registerPeople(
    p.members.map(m => ({
      userId: m.userId,
      username: m.username,
      jobTitle: m.jobTitle,
      avatarUrl: m.avatarUrl,
    })),
  )
  registerPeople(
    (p.bans ?? []).flatMap(b => [
      ...(b.username ? [{ userId: b.userId, username: b.username }] : []),
      ...(b.bannedBy && b.bannedByUsername ? [{ userId: b.bannedBy, username: b.bannedByUsername }] : []),
    ]),
  )
  registerPeople(
    (p.auditLog ?? [])
      .filter((a): a is typeof a & { actorId: string } => !!a.actorId && !!a.actorUsername)
      .map(a => ({ userId: a.actorId, username: a.actorUsername })),
  )

  return {
    id,
    name: p.name,
    color: p.color ?? '#7060fa',
    avatarUrl: p.avatarUrl !== undefined ? resolveAvatarUrl(p.avatarUrl) : (previous?.avatarUrl ?? null),
    description: p.description ?? '',
    isPublic: !!p.isPublic,
    createdAt: p.createdAt ?? '',
    eventId: p.eventId != null ? String(p.eventId) : (previous?.eventId ?? null),
    ownerId,
    roles,
    categories: (p.categories ?? []).map(c => ({ id: String(c.categoryId), name: c.name })),

    members: p.members.map(m => {
      const isOwner = m.role === 'owner' || m.userId === ownerId
      return {
        userId: m.userId,
        roleIds: m.roleIds ? m.roleIds.map(String) : (p.roles?.length ? [] : [roles[isOwner ? 0 : 1].id]),
        joinedAt: m.joinedAt ?? (isOwner ? (p.createdAt ?? '') : ''),
        joinedVia: toJoinMethod(m.joinedVia, isOwner),
        nickname: m.nickname ?? undefined,
        timeoutUntil: m.timeoutUntil ?? null,
      }
    }),

    channels: p.channels.map(c => ({
      id: String(c.channelId),
      name: c.name,
      type: c.type === 'announcement' || c.type === 'voice'
        ? c.type : 'text',
      categoryId: c.categoryId ? String(c.categoryId) : null,
      topic: c.topic ?? '',
      private: !!c.isPrivate,
      allowedRoleIds: (c.allowedRoleIds ?? []).map(String),
      aiAccess: !!c.aiAccess,
    })),

    invites: previous?.invites ?? [],
    bans: (p.bans ?? []).map(b => ({
      userId: b.userId,
      reason: b.reason ?? '',
      at: b.bannedAt,
      by: b.bannedBy ?? '',
    })),
    auditLog: (p.auditLog ?? []).map(a => ({
      id: String(a.auditId),
      at: a.createdAt,
      actorId: a.actorId ?? '',
      action: a.action,
      target: a.target,
      icon: (a.icon || 'clipboard') as IconName,
    })),
    automod: p.automod
      ? {
          enabled: p.automod.enabled,
          blockedWords: [...p.automod.blockedWords],
          blockLinks: p.automod.blockLinks,
          maxMentions: p.automod.maxMentions,
        }
      : {
          enabled: true,
          blockedWords: [],
          blockLinks: false,
          maxMentions: 5,
        },
    muted: detailMuted(p, previous),
  }
}

function detailMuted(p: ProjectDetail, previous?: Group): boolean {
  return p.muted !== undefined ? !!p.muted : (previous?.muted ?? false)
}

function pruneHiddenChannelState(group: Group, previous?: Group): void {
  const visibleIds = new Set(group.channels.filter((c) => canSee(group, c, meId.value)).map((c) => c.id))
  const removedOrHidden = new Set<string>()
  for (const c of group.channels) {
    if (!visibleIds.has(c.id)) removedOrHidden.add(c.id)
  }
  if (previous) {
    for (const c of previous.channels) {
      if (!visibleIds.has(c.id)) removedOrHidden.add(c.id)
    }
  }
  if (!removedOrHidden.size) return
  state.value.messages = state.value.messages.filter((m) => !removedOrHidden.has(m.channelId))
  for (const cid of removedOrHidden) {
    loadedChannels.delete(cid)
    clearTypingUser(cid, meId.value)
    if (typing.value[cid]) {
      const nextTyping = { ...typing.value }
      delete nextTyping[cid]
      typing.value = nextTyping
    }
    if (serverUnread.value[cid]) {
      const nextUnread = { ...serverUnread.value }
      delete nextUnread[cid]
      serverUnread.value = nextUnread
    }
  }
}

function removeGroupLocally(groupId: string): void {
  const existing = findGroup(groupId)
  if (!existing) return
  const channelIds = new Set(existing.channels.map((c) => c.id))
  state.value.messages = state.value.messages.filter((m) => !channelIds.has(m.channelId))
  for (const cid of channelIds) {
    loadedChannels.delete(cid)
    pendingTexts.delete(cid)
    delete state.value.readState[cid]
    delete typing.value[cid]
    delete serverUnread.value[cid]
  }
  if (voice.value?.groupId === groupId) voice.value = null
  state.value.groups = state.value.groups.filter((x) => x.id !== groupId)
}

function replaceGroup(detail: ProjectDetail): Group {
  const id = String(detail.projectId)
  const index = state.value.groups.findIndex(x => x.id === id)
  const previous = index >= 0 ? state.value.groups[index] : undefined
  const next = toGroup(detail, previous)
  if (index === -1) state.value.groups.unshift(next)
  else state.value.groups[index] = next
  pruneHiddenChannelState(next, previous)
  syncProjectMeta(detail)
  return next
}

async function load(id: string, demo = false) {
  if (loadedFor === id) return
  loadedFor = id

  const request = ++version

  voice.value = null
  typing.value = {}
  for (const t of typingTimers.values()) clearTimeout(t)
  typingTimers.clear()
  apiPeople.clear()
  presenceMap.value = {}
  serverUnread.value = {}
  loadedChannels.clear()
  pendingTexts.clear()
  leaveSession.abort()
  leaveSession = new AbortController()
  leaving.value.clear()
  deleteSession.abort()
  deleteSession = new AbortController()
  deleting.value.clear()
  addingMembers.value.clear()
  revokingInvites.value.clear()
  togglingMute.value.clear()
  groupNotice.value = ''
  state.value = { groups: [], messages: [], readState: {} }

  chatRealtime.disconnect()
  localOnly = demo || id === 'guest' || useAuth().isGuest.value

  if (localOnly) {
    const saved = loadJSON<GroupsState | null>(storageKey(id), null)
    state.value = saved && Array.isArray(saved.groups)
      ? saved : createSeed(id)
    return
  }

  chatRealtime.connect()
  groupNotice.value = loadingGroups
  loadAiBot()

  try {
    const list = await getMyProjects()
    if (request !== version) return

    const details = await Promise.all(
      list.map(p => getProject(p.projectId))
    )

    if (request !== version) return

    const mine = details.filter(p => p.members.some(m => m.userId === id))
    state.value.groups = mine.map(p => toGroup(p))
    for (const d of mine) syncProjectMeta(d)

    groupNotice.value = ''
  } catch (error) {
    if (request !== version) return

    groupNotice.value = 'Không tải được nhóm. Nhấn F5 để thử lại.'
    console.error(error)
  }
}

function commit(): void {
  if (localOnly && loadedFor) {
    saveJSON(storageKey(loadedFor), state.value)
  }
}

watch(meId, id => load(id), {
  immediate: true,
  flush: 'sync'
})

watch(
  [
    () => state.value.groups
      .filter(g => hasPerm(g, meId.value, 'VIEW_TASKS'))
      .map(({ id, name, color }) => ({ id, name, color })),
    groupNotice,
  ],
  ([groups, notice]) => {
    if (!localOnly && notice !== loadingGroups) void syncTaskProjects(groups, notice)
  },
  { immediate: true },
)

/* ---------------- Tiện ích nội bộ ---------------- */

function findGroup(groupId: string): Group | undefined {
  return state.value.groups.find((g) => g.id === groupId)
}

function findMember(group: Group, userId: string): GroupMember | undefined {
  return group.members.find((m) => m.userId === userId)
}

function rolePosition(group: Group, roleId: string): number {
  const index = group.roles.findIndex((r) => r.id === roleId)
  return index === -1 ? Number.MAX_SAFE_INTEGER : index
}

/** Vị trí vai trò cao nhất của thành viên (số nhỏ = cao). Chủ nhóm = -1. */
function topPosition(group: Group, userId: string): number {
  if (group.ownerId === userId) return -1
  const member = findMember(group, userId)
  if (!member) return Number.MAX_SAFE_INTEGER
  const positions = member.roleIds.map((id) => rolePosition(group, id))
  return positions.length ? Math.min(...positions) : rolePosition(group, defaultRoleOf(group)?.id ?? '')
}

function defaultRoleOf(group: Group): Role | undefined {
  return group.roles.find((r) => r.isDefault)
}

function permissionSet(group: Group, userId: string): Set<Permission> | 'all' {
  if (group.ownerId === userId) return 'all'
  const member = findMember(group, userId)
  if (!member) return new Set()
  const set = new Set<Permission>()
  const assigned = group.roles.filter((r) => !r.isDefault && member.roleIds.includes(r.id))
  const roles = assigned.length ? assigned : group.roles.filter((r) => r.isDefault)
  for (const role of roles) for (const p of role.permissions) set.add(p)
  return set.has('ADMINISTRATOR') ? 'all' : set
}

function hasPerm(group: Group, userId: string, perm: Permission): boolean {
  const set = permissionSet(group, userId)
  return set === 'all' || set.has(perm)
}

function canSee(group: Group, channel: Channel, userId: string): boolean {
  const set = permissionSet(group, userId)
  if (set === 'all') return true
  if (!set.has('VIEW_CHANNELS')) return false
  if (!channel.private) return true
  const member = findMember(group, userId)
  return !!member && (set.has('MANAGE_CHANNELS') || member.roleIds.some((id) => channel.allowedRoleIds.includes(id)))
}

function isTimedOut(member: GroupMember | undefined): boolean {
  return !!member?.timeoutUntil && new Date(member.timeoutUntil).getTime() > Date.now()
}

function audit(group: Group, action: string, target: string, icon: IconName): void {
  group.auditLog.unshift({ id: uid('a'), at: new Date().toISOString(), actorId: meId.value, action, target, icon })
  group.auditLog.splice(100)
}

/** Thời điểm tin nhắn tăng nghiêm ngặt: hai tin tạo cùng mili-giây vẫn phân biệt được thứ tự đã đọc/chưa đọc. */
let lastStamp = 0
function stamp(): string {
  lastStamp = Math.max(Date.now(), lastStamp + 1)
  return new Date(lastStamp).toISOString()
}

function newMessage(channelId: string, authorId: string, text: string, extra: Partial<Message> = {}): Message {
  return {
    id: uid('m'),
    channelId,
    authorId,
    at: stamp(),
    text,
    reactions: [],
    attachments: [],
    pinned: false,
    replyToId: null,
    threadParentId: null,
    embed: null,
    ...extra,
  }
}

function firstTextChannel(group: Group): Channel | undefined {
  return group.channels.find((c) => c.type === 'text' && c.name === 'chung') ?? group.channels.find((c) => c.type === 'text')
}

/** Chuẩn hoá tên kênh văn bản: chữ thường, khoảng trắng → "-", bỏ ký tự đặc biệt. */
export function normalizeChannelName(name: string, type: Channel['type']): string {
  const trimmed = name.trim().replace(/\s+/g, ' ')
  if (type === 'voice') return trimmed.slice(0, 40)
  return trimmed
    .toLocaleLowerCase('vi')
    .replace(/^#+/, '')
    .replace(/\s/g, '-')
    .replace(/[^\p{L}\p{N}_-]/gu, '')
    .replace(/-{2,}/g, '-')
    .slice(0, 40)
}

function escapeRegExp(text: string): string {
  return text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
}

const stripDiacritics = normalizeText

/* ---------------- Trợ lý AI ----------------
 * Gọi AI thật qua backend (tóm tắt kênh, lập kế hoạch, hỏi tự do). Không gọi được
 * (chế độ Khách, Ollama tắt...) thì trả lời bằng mẫu có sẵn bên dưới, kèm lý do. */

/** Gọi bot: @AI TaskFlow, @Trợ lý AI hoặc @AI (tên dài đứng trước để bỏ trọn cả tag). */
const AI_MENTION = /@(ai taskflow|trợ lý ai|ai)(?![\p{L}\p{N}])/iu
/** Tag gợi ý trong khung soạn tin để gọi Trợ lý AI */
export const AI_TAG = 'AI TaskFlow'

function isAIChannel(channel: Channel): boolean {
  return /(^|-)ai$/.test(channel.name)
}

function planFor(topic: string): PlanItem[] {
  return [
    { title: `Phân tích yêu cầu: ${topic}`, due: isoDay(1), priority: 'high' },
    { title: `Thực hiện: ${topic}`, due: isoDay(3), priority: 'medium' },
    { title: `Kiểm tra & tổng kết: ${topic}`, due: isoDay(5), priority: 'low' },
  ]
}

/** Chủ đề kế hoạch: phần sau "kế hoạch (cho|về)", không có thì lấy tên nhóm. */
function planTopic(group: Group, text: string): string {
  const raw = text.replace(AI_MENTION, '').trim()
  const match = raw.match(/kế\s*hoạch\s*(cho|về)?\s*(.+)/iu)
  return (match?.[2] ?? group.name).replace(/[.?!]+$/, '').trim() || group.name
}

/** Câu trả lời mẫu tại chỗ, không cần AI. */
function buildAIReply(group: Group, channel: Channel, text: string): { text: string; embed: MessageEmbed | null } {
  const plain = stripDiacritics(text)
  const { tasks } = useWorkspace()
  const open = tasks.value.filter((t) => t.status !== 'done').sort((a, b) => a.due.localeCompare(b.due))

  if (detectMode(plain) === 'plan') {
    const topic = planTopic(group, text)
    const nearest = open[0]
    return {
      text:
        `Mình đã lập kế hoạch 3 bước cho “${topic}”.` +
        (nearest ? ` Hiện có ${open.length} việc chưa xong, gần hạn nhất là “${nearest.title}”.` : ''),
      embed: { type: 'plan', title: `Kế hoạch: ${topic}`, items: planFor(topic) },
    }
  }

  if (detectMode(plain) === 'summary') {
    const today = new Date().toDateString()
    const list = state.value.messages.filter(
      (m) => m.channelId === channel.id && !m.system && m.authorId !== AI_BOT_ID && new Date(m.at).toDateString() === today,
    )
    const authors = [...new Set(list.map((m) => personOf(m.authorId).name))]
    return {
      text: list.length
        ? `Hôm nay #${channel.name} có ${list.length} tin nhắn từ ${authors.join(', ')}. Nhóm còn ${open.length} việc chưa xong.`
        : `Hôm nay #${channel.name} chưa có trao đổi nào. Nhóm còn ${open.length} việc chưa xong.`,
      embed: null,
    }
  }

  return {
    text: 'Mình đã ghi nhận! Bạn có thể nhờ mình “lập kế hoạch …” để tạo danh sách công việc, hoặc “tóm tắt kênh”.',
    embed: null,
  }
}

/** User_Id của tài khoản bot AI TaskFlow trên máy chủ: tin của nó hiển thị như tin của Trợ lý AI. */
let aiBotUserId: string | null = null

/** Hỏi máy chủ id của bot (một lần mỗi lần tải nhóm) rồi đổi các tin đã tải của bot sang Trợ lý AI. */
function loadAiBot(): void {
  getAiBot()
    .then((id) => {
      aiBotUserId = id
      if (id) for (const m of state.value.messages) if (m.authorId === id) m.authorId = AI_BOT_ID
    })
    .catch(() => {})
}

/** Nhóm/kênh trên máy chủ có id dạng số; gửi kèm để backend lưu câu trả lời dưới tên bot. */
function serverIds(group: Group, channel: Channel): { projectId?: number; channelId?: number } {
  if (localOnly || !/^\d+$/.test(group.id) || !/^\d+$/.test(channel.id)) return {}
  return { projectId: Number(group.id), channelId: Number(channel.id) }
}

/** Tin của bot: lấy từ máy chủ nếu đã lưu (cả nhóm thấy), không thì tin tạm chỉ người hỏi thấy. */
function botMessage(channelId: string, r: Pick<GroupAiReply, 'saved'>, text: string, extra: Partial<Message>): Message {
  if (r.saved) {
    aiBotUserId = r.saved.authorId
    return newMessage(channelId, AI_BOT_ID, r.saved.content, {
      ...extra,
      id: String(r.saved.messageId),
      at: r.saved.sendAt,
      replyToId: null,
      onlyMe: false,
    })
  }
  return newMessage(channelId, AI_BOT_ID, text, { ...extra, onlyMe: !localOnly })
}

function setAITyping(channelId: string, on: boolean): void {
  const others = (typing.value[channelId] ?? []).filter((id) => id !== AI_BOT_ID)
  typing.value = { ...typing.value, [channelId]: on ? [...others, AI_BOT_ID] : others }
}

/** Dữ liệu gửi cho AI: tin gần nhất trong kênh (bỏ tin hệ thống, tin của bot và các câu gọi bot). */
function buildAIRequest(group: Group, channel: Channel, text: string) {
  const mode = detectMode(stripDiacritics(text))
  const messages = state.value.messages
    .filter((m) => m.channelId === channel.id && !m.system && m.authorId !== AI_BOT_ID && m.text.trim() && !AI_MENTION.test(m.text))
    .slice(-CONTEXT_MESSAGES)
    .map((m) => ({ author: personOf(m.authorId).name, text: m.text, at: m.at }))

  let tasks: string | undefined
  if (mode === 'ask') {
    const project = projects.find((p) => p.groupId === group.id)
    if (project) {
      const { tasks: all } = useWorkspace()
      tasks = tasksContext(
        all.value.filter((t) => t.projectId === project.id),
        (id) => personOf(id).name,
      )
    }
  }

  return {
    mode,
    question: text.replace(AI_MENTION, '').trim() || text.trim(),
    topic: mode === 'plan' ? planTopic(group, text) : undefined,
    channelName: channel.name,
    messages,
    tasks,
    ...serverIds(group, channel),
  }
}

function scheduleAIReply(group: Group, channel: Channel, text: string, threadParentId: string | null): void {
  const channelId = channel.id
  const ownerKey = loadedFor
  // Người dùng đã đăng xuất/đổi tài khoản hoặc nhóm đã bị xoá thì bỏ câu trả lời
  const stillHere = () => ownerKey === loadedFor && !!findGroup(group.id)
  const post = (reply: { text: string; embed: MessageEmbed | null; saved?: GroupAiReply['saved'] }) => {
    const m = botMessage(channelId, reply, reply.text, { embed: reply.embed, threadParentId })
    if (!state.value.messages.some((x) => x.id === m.id)) state.value.messages.push(m)
    commit()
  }

  setAITyping(channelId, true)

  if (!aiResponder) {
    setTimeout(() => {
      setAITyping(channelId, false)
      if (stillHere()) post(buildAIReply(group, channel, text))
    }, aiDelay)
    return
  }

  const req = buildAIRequest(group, channel, text)
  aiResponder(req)
    .then((r) => ({
      text: r.text,
      saved: r.saved,
      embed: r.plan ? ({ type: 'plan', title: `Kế hoạch: ${req.topic}`, items: r.plan } as MessageEmbed) : null,
    }))
    .catch((e: unknown) => {
      const why = describeGroupAiError(e)
      if (req.mode === 'ask') return { text: why, embed: null }
      // Tóm tắt / kế hoạch vẫn có bản đơn giản dùng được
      const local = buildAIReply(group, channel, text)
      return { text: `${why} Tạm trả lời bằng mẫu có sẵn:\n${local.text}`, embed: local.embed }
    })
    .then((reply) => {
      setAITyping(channelId, false)
      if (stillHere()) post(reply)
    })
}

/** Được gọi Trợ lý AI trong kênh này không (kênh bật AI và có quyền dùng AI). */
function aiAllowed(group: Group, channel: Channel): boolean {
  if (channel.type !== 'text' || !channel.aiAccess || !hasPerm(group, meId.value, 'USE_AI')) return false
  // Nhóm cục bộ (Khách/demo) cần bot là thành viên; nhóm trên máy chủ dùng tài khoản bot AI TaskFlow
  return !localOnly || !!findMember(group, AI_BOT_ID)
}

/**
 * Hỏi AI về một tin nhắn, giống "Hỏi Meta AI": AI đọc tin đó cùng các tin trước nó rồi trả lời
 * ngay dưới tin, kèm câu hỏi riêng nếu có. Ở nhóm trên máy chủ (đã cấu hình bot) câu trả lời được lưu
 * vào kênh cho cả nhóm thấy; không thì chỉ người hỏi thấy.
 */
function askAIAboutMessage(messageId: string, question = ''): ActionResult<true> {
  const target = state.value.messages.find((m) => m.id === messageId)
  if (!target || target.system || target.authorId === AI_BOT_ID) return fail('Không phân tích được tin nhắn này.')
  const group = state.value.groups.find((g) => g.channels.some((c) => c.id === target.channelId))
  const channel = group?.channels.find((c) => c.id === target.channelId)
  if (!group || !channel) return fail('Không tìm thấy kênh của tin nhắn.')
  if (!aiAllowed(group, channel)) return fail('Kênh này chưa bật Trợ lý AI hoặc bạn chưa có quyền dùng AI.')
  if ((typing.value[channel.id] ?? []).includes(AI_BOT_ID)) return fail('Trợ lý AI đang trả lời, chờ chút nhé.')

  const channelId = channel.id
  const ownerKey = loadedFor
  const inChannel = state.value.messages.filter((m) => m.channelId === channelId && !m.system && m.authorId !== AI_BOT_ID && m.text.trim())
  const before = inChannel.slice(0, Math.max(0, inChannel.indexOf(target))).slice(-15)
  const line = (m: Message) => ({ author: personOf(m.authorId).name, text: m.text, at: m.at })
  const req = {
    mode: 'message' as const,
    question: question.trim(),
    target: line(target),
    channelName: channel.name,
    messages: before.map(line),
    ...serverIds(group, channel),
  }

  setAITyping(channelId, true)
  const answer: Promise<GroupAiReply> = aiResponder
    ? aiResponder(req)
    : Promise.reject(new Error('User chưa đăng nhập'))
  answer
    .catch((e: unknown): GroupAiReply => ({ text: describeGroupAiError(e), plan: null, saved: null }))
    .then((r) => {
      setAITyping(channelId, false)
      if (ownerKey !== loadedFor || !state.value.messages.some((m) => m.id === messageId)) return
      const m = botMessage(channelId, r, r.text, { replyToId: messageId, threadParentId: target.threadParentId ?? null })
      if (!state.value.messages.some((x) => x.id === m.id)) state.value.messages.push(m)
      commit()
    })
  return ok(true)
}

/* ---------------- Danh bạ ---------------- */

function personOf(userId: string): Person {
  void peopleVersion.value
  if (userId === meId.value) {
    const { profile } = useProfile()
    return {
      id: userId,
      name: profile.value.displayName || 'Bạn',
      username: useAuth().user.value?.username ?? 'ban',
      jobTitle: profile.value.jobTitle || undefined,
      color: '#7060fa',
      status: 'online',
      avatar: profile.value.avatar,
    }
  }
  const base = (
    apiPeople.get(userId) ??
    PEOPLE.find((p) => p.id === userId) ?? {
      id: userId,
      name: 'Người dùng đã rời',
      username: 'unknown',
      color: '#5b6b88',
      status: 'offline' as const,
    }
  )
  const liveStatus = presenceMap.value[userId]
  return liveStatus ? { ...base, status: liveStatus } : base
}

const typingLastSent = new Map<string, number>()

function sortChannelMessages(list: Message[]): Message[] {
  return [...list].sort((a, b) => {
    const t = a.at.localeCompare(b.at)
    if (t !== 0) return t
    const na = Number(a.id)
    const nb = Number(b.id)
    if (!Number.isNaN(na) && !Number.isNaN(nb)) return na - nb
    return a.id.localeCompare(b.id)
  })
}

function upsertChannelMessage(msg: Message): void {
  const index = state.value.messages.findIndex((m) => m.id === msg.id)
  if (index >= 0) {
    state.value.messages[index] = msg
    return
  }
  state.value.messages = sortChannelMessages([...state.value.messages, msg])
}

let realtimeBound = false

function bindRealtimeEvents(): void {
  if (realtimeBound) return
  realtimeBound = true
  chatRealtime.on((ev) => {
    if (localOnly) return
    switch (ev.type) {
      case 'OnlineUsersSnapshot': {
        const next: Record<string, PresenceStatus> = {}
        for (const id of ev.userIds) next[id] = 'online'
        presenceMap.value = next
        break
      }
      case 'PresenceChanged': {
        presenceMap.value = { ...presenceMap.value, [ev.userId]: ev.status }
        break
      }
      case 'MessageCreated': {
        const msg = toApiMessage(ev.message)
        const gid = String(ev.message.projectId)
        const cid = msg.channelId
        const g = findGroup(gid)
        const c = g?.channels.find((x) => x.id === cid)
        if (g && c && !canSee(g, c, meId.value)) return
        clearTypingUser(cid, msg.authorId)
        if (loadedChannels.has(cid)) {
          upsertChannelMessage(msg)
        } else if (!msg.threadParentId && msg.authorId !== meId.value && msg.at > (state.value.readState[cid] ?? '')) {
          const cur = serverUnread.value[cid] ?? { count: 0, mentions: 0 }
          const mention = g && mentionsMeIn(g, msg) ? 1 : 0
          serverUnread.value = {
            ...serverUnread.value,
            [cid]: { count: cur.count + 1, mentions: cur.mentions + mention },
          }
        }
        if (msg.authorId === meId.value && !msg.threadParentId && msg.at > (state.value.readState[cid] ?? '')) {
          state.value.readState[cid] = msg.at
        }
        break
      }
      case 'MessageUpdated': {
        const msg = toApiMessage(ev.message)
        const index = state.value.messages.findIndex((m) => m.id === msg.id)
        if (index >= 0) state.value.messages[index] = msg
        break
      }
      case 'MessageDeleted': {
        const mid = String(ev.messageId)
        state.value.messages = state.value.messages.filter((m) => m.id !== mid && m.threadParentId !== mid)
        break
      }
      case 'MessagePinned': {
        const msg = state.value.messages.find((m) => m.id === String(ev.messageId))
        if (msg) msg.pinned = ev.pinned
        break
      }
      case 'MessageReactionsUpdated': {
        const msg = state.value.messages.find((m) => m.id === String(ev.messageId))
        if (msg) msg.reactions = ev.reactions.map((r) => ({ emoji: r.emoji, userIds: [...r.userIds] }))
        break
      }
      case 'TypingChanged': {
        if (ev.userId !== meId.value) {
          setTypingUser(String(ev.channelId), ev.userId, ev.isTyping)
        }
        break
      }
      case 'ReadStateUpdated': {
        const cid = String(ev.channelId)
        if ((state.value.readState[cid] ?? '') < ev.lastReadAt) {
          state.value.readState[cid] = ev.lastReadAt
        }
        if (serverUnread.value[cid]) {
          const next = { ...serverUnread.value }
          delete next[cid]
          serverUnread.value = next
        }
        break
      }
      case 'ProjectMuteUpdated': {
        const g = findGroup(String(ev.projectId))
        if (g) g.muted = ev.muted
        break
      }
      case 'ProjectUpdated': {
        const session = version
        const pid = ev.projectId
        const gid = String(pid)
        const wasPresent = !!findGroup(gid)
        void getProject(pid)
          .then((detail) => {
            if (session !== version || localOnly) return
            if (!detail.members.some((m) => m.userId === meId.value)) {
              removeGroupLocally(gid)
              void chatRealtime.invoke('LeaveProject', pid)
              return
            }
            replaceGroup(detail)
            if (!wasPresent) void chatRealtime.invoke('JoinProject', pid)
          })
          .catch((e) => {
            if (session !== version || localOnly) return
            if (e instanceof ApiError && (e.status === 403 || e.status === 404)) {
              removeGroupLocally(gid)
              void chatRealtime.invoke('LeaveProject', pid)
            }
          })
        break
      }
      case 'UserProfileUpdated': {
        registerPeople([
          {
            userId: ev.userId,
            username: ev.username,
            jobTitle: ev.jobTitle,
            avatarUrl: ev.avatarUrl,
          },
        ])
        break
      }
      case 'Reconnected': {
        const session = version
        for (const g of state.value.groups) {
          if (!/^[1-9]\d*$/.test(g.id)) continue
          void getProject(Number(g.id))
            .then((detail) => {
              if (session !== version || localOnly) return
              if (detail.members.some((m) => m.userId === meId.value)) replaceGroup(detail)
            })
            .catch(() => {})
        }
        break
      }
    }
  })
}

function mentionsMeIn(g: Group, message: Message): boolean {
  if (message.authorId === meId.value) return false
  const text = message.text
  if (text.includes('@everyone')) return true
  const me = findMember(g, meId.value)
  const myNick = me?.nickname
  if ((myNick && text.includes(`@${myNick}`)) || text.includes(`@${personOf(meId.value).name}`)) return true
  if (!me) return false
  return g.roles.some((r) => !r.isDefault && me.roleIds.includes(r.id) && r.mentionable && text.includes(`@${r.name}`))
}

/* =============================================================
 * API công khai
 * ============================================================= */

export function useGroups() {
  bindRealtimeEvents()
  load(meId.value)

  const groups = computed(() => state.value.groups)
  const messages = computed(() => state.value.messages)

  /* ----- Truy vấn ----- */

  const group = (groupId: string) => findGroup(groupId)

  function can(groupId: string, perm: Permission, userId = meId.value): boolean {
    const g = findGroup(groupId)
    return !!g && hasPerm(g, userId, perm)
  }

  function visibleChannels(groupId: string): Channel[] {
    const g = findGroup(groupId)
    return g ? g.channels.filter((c) => canSee(g, c, meId.value)) : []
  }

  function canSeeChannel(groupId: string, channelId: string, userId = meId.value): boolean {
    const g = findGroup(groupId)
    const c = g?.channels.find((x) => x.id === channelId)
    return !!g && !!c && canSee(g, c, userId)
  }

  function member(groupId: string, userId: string): GroupMember | undefined {
    const g = findGroup(groupId)
    return g && findMember(g, userId)
  }

  /** Vai trò của thành viên, xếp từ cao xuống thấp (không gồm @everyone). */
  function memberRoles(groupId: string, userId: string): Role[] {
    const g = findGroup(groupId)
    const m = g && findMember(g, userId)
    if (!g || !m) return []
    return g.roles.filter((r) => !r.isDefault && m.roleIds.includes(r.id))
  }

  function displayName(groupId: string, userId: string): string {
    return member(groupId, userId)?.nickname || personOf(userId).name
  }

  /** Màu tên = màu vai trò cao nhất. */
  function nameColor(groupId: string, userId: string): string | null {
    return memberRoles(groupId, userId)[0]?.color ?? null
  }

  function isTimedOutIn(groupId: string, userId = meId.value): boolean {
    return isTimedOut(member(groupId, userId))
  }

  function channelMessages(channelId: string): Message[] {
    return state.value.messages.filter((m) => m.channelId === channelId && !m.threadParentId)
  }
  function isApiChannel(groupId: string, channelId: string): boolean {
    return /^[1-9]\d*$/.test(groupId) && /^[1-9]\d*$/.test(channelId)
  }

  async function loadChannelMessages(
    groupId: string, channelId: string, signal: AbortSignal
  ): Promise<ActionResult<null>> {
    if (localOnly) return ok(null)
    if (!canSeeChannel(groupId, channelId)) return fail('Bạn không có quyền xem kênh này.')
    if (!isApiChannel(groupId, channelId)) {
      return fail('Kênh này chưa được lưu trên máy chủ.')
    }

    const session = version
    // Chỉ thay lịch sử cũ. Giữ tin vừa gửi trong lúc chờ GET và thẻ cục bộ.
    const replaced = new Set(
      state.value.messages
        .filter((m) => m.channelId === channelId && /^\d+$/.test(m.id))
        .map((m) => m.id),
    )
    try {
      const rows = await getChannelMessages(Number(groupId), Number(channelId), signal)
      if (signal.aborted || session !== version) return fail('Phiên tải đã kết thúc.')
      if (!canSeeChannel(groupId, channelId)) return fail('Bạn không có quyền xem kênh này.')
      const history = rows.map(toApiMessage)
      for (const m of history) replaced.add(m.id)
      loadedChannels.add(channelId)
      if (serverUnread.value[channelId]) {
        const next = { ...serverUnread.value }
        delete next[channelId]
        serverUnread.value = next
      }
      const others = state.value.messages.filter((m) => m.channelId !== channelId || !replaced.has(m.id))
      const channelOnly = sortChannelMessages([...history, ...others.filter((m) => m.channelId === channelId)])
      state.value.messages = [...others.filter((m) => m.channelId !== channelId), ...channelOnly]
      return ok(null)
    } catch (error) {
      if (error instanceof ApiError && [403, 404].includes(error.status)) {
        return fail('Bạn không thể truy cập kênh này.')
      }
      return fail('Không tải được tin nhắn. Nhấn F5 để thử lại.')
    }
  }

  async function searchChannelMessagesFromForm(
    groupId: string,
    channelId: string,
    query: string,
    signal: AbortSignal,
  ): Promise<ActionResult<Message[]>> {
    if (localOnly) {
      const q = query.trim().toLowerCase()
      const local = channelMessages(channelId).filter((m) => !q || m.text.toLowerCase().includes(q))
      return ok(local)
    }
    if (!canSeeChannel(groupId, channelId)) return fail('Bạn không có quyền xem kênh này.')
    if (!isApiChannel(groupId, channelId)) return ok([])
    const clean = query.trim()
    if (!clean) return ok(channelMessages(channelId))
    try {
      const rows = await getChannelMessages(Number(groupId), Number(channelId), signal, { q: clean, limit: 100 })
      if (signal.aborted) return fail('')
      return ok(rows.map(toApiMessage))
    } catch (error) {
      if (signal.aborted) return fail('')
      return fail(apiActionError(error, 'Không tìm được tin nhắn trên máy chủ.'))
    }
  }



  function threadReplies(parentId: string): Message[] {
    return state.value.messages.filter((m) => m.threadParentId === parentId)
  }

  function findMessage(messageId: string): Message | undefined {
    return state.value.messages.find((m) => m.id === messageId)
  }

  function mentionsMe(groupId: string, message: Message): boolean {
    if (message.authorId === meId.value) return false
    const text = message.text
    if (text.includes('@everyone')) return true
    if (text.includes(`@${displayName(groupId, meId.value)}`) || text.includes(`@${personOf(meId.value).name}`)) return true
    return memberRoles(groupId, meId.value).some((r) => r.mentionable && text.includes(`@${r.name}`))
  }

  function unreadIn(channelId: string): Message[] {
    const since = state.value.readState[channelId] ?? ''
    return state.value.messages.filter((m) => m.channelId === channelId && !m.threadParentId && m.authorId !== meId.value && m.at > since)
  }

  function unreadCount(channelId: string): number {
    if (!localOnly && !loadedChannels.has(channelId)) {
      return serverUnread.value[channelId]?.count ?? 0
    }
    return unreadIn(channelId).length
  }

  function groupUnread(groupId: string): { count: number; mentions: number } {
    let count = 0
    let mentions = 0
    for (const c of visibleChannels(groupId)) {
      if (c.type === 'voice') continue
      if (!localOnly && !loadedChannels.has(c.id)) {
        const cached = serverUnread.value[c.id]
        if (cached) {
          count += cached.count
          mentions += cached.mentions
        }
        continue
      }
      const list = unreadIn(c.id)
      count += list.length
      mentions += list.filter((m) => mentionsMe(groupId, m)).length
    }
    return { count, mentions }
  }

  const totalUnread = computed(() => state.value.groups.reduce((sum, g) => sum + (g.muted ? 0 : groupUnread(g.id).count), 0))

  function markRead(channelId: string): void {
    const latest = state.value.messages.reduce((max, m) => (m.channelId === channelId && m.at > max ? m.at : max), '')
    const now = new Date().toISOString()
    const value = latest > now ? latest : now
    if ((state.value.readState[channelId] ?? '') < value) {
      state.value.readState[channelId] = value
    }
    if (serverUnread.value[channelId]) {
      const next = { ...serverUnread.value }
      delete next[channelId]
      serverUnread.value = next
    }
    commit()
  }

  async function markReadFromServer(groupId: string, channelId: string): Promise<void> {
    markRead(channelId)
    if (localOnly || !isApiChannel(groupId, channelId)) return
    try {
      const res = await markChannelReadApi(Number(groupId), Number(channelId), state.value.readState[channelId])
      if ((state.value.readState[channelId] ?? '') < res.lastReadAt) {
        state.value.readState[channelId] = res.lastReadAt
      }
    } catch {
      /* Giữ trạng thái cục bộ nếu mạng tạm thời gián đoạn */
    }
  }

  function markGroupRead(groupId: string): void {
    for (const c of visibleChannels(groupId)) markRead(c.id)
  }

  async function markGroupReadFromServer(groupId: string): Promise<ActionResult<null>> {
    markGroupRead(groupId)
    if (localOnly || !/^[1-9]\d*$/.test(groupId)) return ok(null)
    try {
      await markProjectReadApi(Number(groupId))
      return ok(null)
    } catch (e) {
      return fail(apiActionError(e, 'Không đánh dấu đã đọc được trên máy chủ.'))
    }
  }

  async function toggleGroupMuteFromForm(groupId: string, nextMuted?: boolean): Promise<ActionResult<boolean>> {
    const g = findGroup(groupId)
    if (!g) return fail('Không tìm thấy nhóm.')
    const target = nextMuted ?? !g.muted
    if (localOnly) {
      g.muted = target
      commit()
      return ok(g.muted)
    }
    if (!/^[1-9]\d*$/.test(groupId)) return fail('Nhóm chưa lưu trên máy chủ.')
    if (togglingMute.value.has(groupId)) return fail('Đang cập nhật thông báo.')

    togglingMute.value.add(groupId)
    const request = version
    try {
      const res = await updateProjectMute(Number(groupId), target)
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      g.muted = res.muted
      return ok(res.muted)
    } catch (e) {
      return fail(apiActionError(e, 'Không cập nhật được trạng thái thông báo.'))
    } finally {
      togglingMute.value.delete(groupId)
    }
  }

  /* ----- Nhóm ----- */
async function createFromForm(input: CreateGroupInput): Promise<ActionResult<Group>> {
  if (localOnly) return createGroup(input)
  if (groupNotice.value) return fail(groupNotice.value)

  const name = input.name.trim()
  if (!name) return fail('Vui lòng nhập tên nhóm.')

  const request = version
  let saved = false

  try {
    const { projectId } = await createProject({
      name,
      description: input.description?.trim(),
      color: input.color,
      template: input.template ?? 'blank',
      isPublic: !!input.isPublic,
      memberIds: [...new Set(input.memberIds ?? [])].filter(id => id !== meId.value),
    })

    saved = true

    if (request !== version)
      return fail('Tài khoản đã thay đổi.')

    const detail = await getProject(projectId)

    if (request !== version ||
        !detail.members.some(m => m.userId === meId.value)) {
      return fail('Phiên đã thay đổi. Hãy tải lại trang.')
    }

    const group = replaceGroup(detail)
    void chatRealtime.invoke('JoinProject', detail.projectId)

    return ok(group)
  } catch (e) {
    console.error(e)

    if (request !== version)
      return fail('Tài khoản đã thay đổi.')

    if (saved) {
      groupNotice.value = 'Đã tạo nhóm nhưng chưa tải được. Nhấn F5, đừng tạo lại.'
      return fail(groupNotice.value)
    }

    return fail('Chưa xác nhận được kết quả. Nhấn F5 kiểm tra trước khi thử lại.')
  }
}

  async function addMembersFromForm(groupId: string, userIds: string[]): Promise<ActionResult<number>> {
    if (localOnly) return addMembers(groupId, userIds, 'invite')
    const g = findGroup(groupId)
    if (!g || !/^[1-9]\d*$/.test(groupId)) return fail('Không tìm thấy nhóm trên máy chủ.')
    if (!hasPerm(g, meId.value, 'MANAGE_MEMBERS')) return fail('Bạn không có quyền thêm thành viên.')
    const ids = [...new Set(userIds)].filter(id => id !== meId.value && !findMember(g, id))
    if (!ids.length) return fail('Chọn ít nhất một người chưa ở trong nhóm.')
    if (ids.length > 50) return fail('Chỉ thêm tối đa 50 người mỗi lần.')
    if (addingMembers.value.has(groupId)) return fail('Đang thêm thành viên.')

    const request = version
    addingMembers.value.add(groupId)
    try {
      const res = await addProjectMembers(Number(groupId), ids)
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      registerPeople(res.members)
      const fallbackRoleId = g.roles.find(r => !r.isDefault && !r.managed && r.name === 'Thành viên')?.id ?? g.roles[1]?.id
      for (const m of res.members) {
        if (findMember(g, m.userId)) continue
        const isOwner = m.role === 'owner' || m.userId === g.ownerId
        g.members.push({
          userId: m.userId,
          roleIds: m.roleIds ? m.roleIds.map(String) : (fallbackRoleId ? [fallbackRoleId] : []),
          joinedAt: m.joinedAt ?? new Date().toISOString(),
          joinedVia: toJoinMethod(m.joinedVia, isOwner),
          nickname: m.nickname ?? undefined,
          timeoutUntil: m.timeoutUntil ?? null,
        })
      }
      return ok(res.added)
    } catch (error) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      if (error instanceof ApiError) {
        if (error.status === 401) return fail('Phiên đã hết hạn. Hãy đăng nhập lại.')
        if (error.status === 403) return fail(error.message || 'Bạn không có quyền thêm thành viên.')
        if (error.status === 404) return fail('Nhóm không còn tồn tại hoặc bạn đã mất quyền truy cập.')
        if (error.status === 400 || error.status === 409) return fail(error.message)
      }
      return fail('Chưa xác nhận được kết quả thêm thành viên. Nhấn F5 kiểm tra trước khi thử lại.')
    } finally {
      addingMembers.value.delete(groupId)
    }
  }
  function createGroup(input: CreateGroupInput): ActionResult<Group> {
    const name = input.name.trim()
    if (!name) return fail('Vui lòng nhập tên nhóm.')
    if (name.length > 60) return fail('Tên nhóm tối đa 60 ký tự.')
    const id = uid('g')
    const roles = defaultRoles(id)
    const [adminRole, memberRole, botRole] = roles
    const { categories, channels } = buildChannels(id, input.template ?? 'project')
    const now = new Date().toISOString()
    const via: JoinMethod = input.joinedVia ?? 'added'
    const memberIds = [...new Set(input.memberIds ?? [])].filter((x) => x !== meId.value && x !== AI_BOT_ID)

    const g: Group = {
      id,
      name,
      color: input.color ?? GROUP_COLORS[state.value.groups.length % GROUP_COLORS.length],
      icon: null,
      description: input.description?.trim() ?? '',
      ownerId: meId.value,
      createdAt: now,
      roles,
      categories,
      channels,
      members: [
        { userId: meId.value, roleIds: [adminRole.id], joinedAt: now, joinedVia: 'owner', timeoutUntil: null },
        ...memberIds.map((userId) => ({ userId, roleIds: [memberRole.id], joinedAt: now, joinedVia: via, timeoutUntil: null })),
        { userId: AI_BOT_ID, roleIds: [botRole.id], joinedAt: now, joinedVia: 'added' as const, timeoutUntil: null },
      ],
      invites: [],
      bans: [],
      auditLog: [],
      automod: { enabled: true, blockedWords: [], blockLinks: false, maxMentions: 5 },
      eventId: input.eventId ?? null,
      isPublic: !!input.isPublic,
      muted: false,
    }
    audit(g, 'đã tạo nhóm', name, 'sparkles')
    state.value.groups.push(g)
    // Mỗi nhóm có một dự án tương ứng bên mục Công việc
    ensureProject(g)

    const welcome = firstTextChannel(g)
    if (welcome) {
      const names = memberIds.map((x) => personOf(x).name)
      const text = input.eventId
        ? `Nhóm được tạo từ sự kiện trong Lịch với ${names.length} thành viên${names.length ? `: ${names.join(', ')}` : ''}.`
        : `${personOf(meId.value).name} đã tạo nhóm${names.length ? ` và thêm ${names.join(', ')}` : ''}.`
      const msg = newMessage(welcome.id, meId.value, text, { system: true })
      state.value.messages.push(msg)
      // Tin hệ thống của chính mình coi như đã đọc; tin đến sau (vd. thẻ sự kiện) vẫn là chưa đọc
      state.value.readState[welcome.id] = msg.at
    }
    commit()
    return ok(g)
  }

  function canEditGroupInfo(groupId: string): boolean {
    const g = findGroup(groupId)
    return !!g && hasPerm(g, meId.value, 'ADMINISTRATOR')
  }

  async function saveGroupInfo(groupId: string, input: ProjectSettings): Promise<ActionResult<Group>> {
    if (localOnly) return updateGroup(groupId, input)

    const g = findGroup(groupId)
    if (!g) return fail('Không tìm thấy nhóm.')
    if (!canEditGroupInfo(groupId)) return fail('Chỉ chủ nhóm mới sửa được thông tin nhóm.')

    const name = input.name.trim()
    const description = input.description.trim()
    const color = input.color.trim()
    if (!name || name.length > 60) return fail('Tên nhóm cần từ 1 đến 60 ký tự.')
    if (description.length > 160) return fail('Mô tả tối đa 160 ký tự.')
    if (!/^#[0-9a-f]{6}$/i.test(color)) return fail('Màu nhóm không hợp lệ.')

    const request = version
    try {
      const saved = await saveProjectSettings(Number(groupId), {
        name,
        description,
        color,
        isPublic: input.isPublic,
      })
      if (request !== version || findGroup(groupId) !== g || String(saved.projectId) !== groupId) {
        return fail('Phiên hoặc nhóm đã thay đổi. Hãy tải lại trang.')
      }
      // Giữ nguyên danh sách thành viên, kênh và dữ liệu chat đang mở.
      g.name = saved.name
      g.description = saved.description
      g.color = saved.color
      g.isPublic = saved.isPublic
      return ok(g)
    } catch (error) {
      if (error instanceof ApiError) {
        if (error.status === 400) return fail('Kiểm tra lại tên, mô tả và màu nhóm.')
        if (error.status === 401) return fail('Phiên đã hết hạn. Hãy đăng nhập lại.')
        if (error.status === 403) return fail('Bạn không có quyền sửa nhóm này.')
        if (error.status === 404) return fail('Không tìm thấy nhóm hoặc bạn đã mất quyền truy cập.')
      }
      return fail('Chưa xác nhận được kết quả lưu. Kiểm tra kết nối và tải lại trước khi thử lại.')
    }
  }

  async function saveGroupAvatar(
    groupId: string,
    blob: Blob | null,
    previewDataUrl?: string | null,
  ): Promise<ActionResult<string | null>> {
    const g = findGroup(groupId)
    if (!g) return fail('Không tìm thấy nhóm.')
    if (!canEditGroupInfo(groupId)) return fail('Chỉ quản trị viên mới sửa được ảnh đại diện nhóm.')

    if (localOnly || !/^[1-9]\d*$/.test(groupId)) {
      g.avatarUrl = blob ? (previewDataUrl ?? null) : null
      commit()
      return ok(g.avatarUrl)
    }

    const request = version
    try {
      const saved = blob
        ? await uploadProjectAvatar(Number(groupId), blob, 'avatar.jpg')
        : await deleteProjectAvatar(Number(groupId))
      if (request !== version || findGroup(groupId) !== g || String(saved.projectId) !== groupId) {
        return fail('Phiên hoặc nhóm đã thay đổi. Hãy tải lại trang.')
      }
      g.avatarUrl = resolveAvatarUrl(saved.avatarUrl)
      return ok(g.avatarUrl)
    } catch (error) {
      if (error instanceof ApiError) {
        if (error.status === 400) return fail(error.message || 'Chỉ nhận ảnh JPG hoặc PNG hợp lệ.')
        if (error.status === 401) return fail('Phiên đã hết hạn. Hãy đăng nhập lại.')
        if (error.status === 403) return fail('Bạn không có quyền sửa ảnh đại diện nhóm.')
        if (error.status === 404) return fail('Không tìm thấy nhóm hoặc bạn đã mất quyền truy cập.')
        if (error.status === 413) return fail('Ảnh đại diện vượt quá giới hạn 5 MB.')
      }
      return fail('Chưa xác nhận được kết quả lưu ảnh nhóm. Hãy thử lại.')
    }
  }

  function updateGroup(groupId: string, patch: Partial<Pick<Group, 'name' | 'description' | 'color' | 'isPublic' | 'muted'>>): ActionResult<Group> {
    const g = findGroup(groupId)
    if (!g) return fail('Không tìm thấy nhóm.')
    const settingsChange = patch.name !== undefined || patch.description !== undefined || patch.color !== undefined || patch.isPublic !== undefined
    if (settingsChange && !localOnly) return fail('Hãy lưu thông tin qua cài đặt nhóm.')
    if (settingsChange && !hasPerm(g, meId.value, 'ADMINISTRATOR')) return fail('Bạn không có quyền sửa nhóm.')
    if (patch.name !== undefined) {
      const name = patch.name.trim()
      if (!name) return fail('Vui lòng nhập tên nhóm.')
      if (name !== g.name) audit(g, 'đã đổi tên nhóm thành', name, 'pencil')
      g.name = name
    }
    if (patch.description !== undefined) g.description = patch.description.trim()
    if (patch.color !== undefined) g.color = patch.color
    if (patch.isPublic !== undefined) g.isPublic = patch.isPublic
    if (patch.muted !== undefined) g.muted = patch.muted
    if (settingsChange) syncProject(g.id, { name: g.name, color: g.color })
    commit()
    return ok(g)
  }

  function isDeleting(groupId: string): boolean {
    return deleting.value.has(groupId)
  }

  async function deleteFromForm(groupId: string): Promise<ActionResult<null>> {
    if (localOnly) return deleteGroup(groupId)
    const g = findGroup(groupId)
    if (!g || !/^[1-9]\d*$/.test(groupId)) return fail('Không tìm thấy nhóm trên máy chủ.')
    if (g.ownerId !== meId.value) return fail('Chỉ chủ nhóm mới xoá được nhóm.')
    if (isDeleting(groupId)) return fail('Đang xử lý yêu cầu xoá nhóm.')

    const { signal } = deleteSession
    deleting.value.add(groupId)
    try {
      await deleteProject(Number(groupId), signal)
      if (signal.aborted || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')

      // Chỉ dọn dữ liệu trên giao diện sau khi API xác nhận đã xoá.
      const channelIds = new Set(g.channels.map(c => c.id))
      state.value.messages = state.value.messages.filter(m => !channelIds.has(m.channelId))
      for (const id of channelIds) {
        pendingTexts.delete(id)
        delete state.value.readState[id]
        delete typing.value[id]
      }
      if (voice.value?.groupId === groupId) voice.value = null
      // Watcher syncTaskProjects sẽ gỡ cả công việc của nhóm khỏi tài khoản này.
      state.value.groups = state.value.groups.filter(item => item.id !== groupId)
      return ok(null)
    } catch (error) {
      if (signal.aborted) return fail('Phiên đã thay đổi.')
      if (error instanceof ApiError) {
        if (error.status === 401) return fail('Phiên đã hết hạn. Hãy đăng nhập lại.')
        if (error.status === 403) return fail('Chỉ chủ nhóm mới xoá được nhóm.')
        if (error.status === 404) return fail('Nhóm không còn tồn tại hoặc bạn đã mất quyền truy cập.')
      }
      return fail('Chưa xác nhận được kết quả xoá nhóm. Hãy kiểm tra kết nối và nhấn F5.')
    } finally {
      if (!signal.aborted) deleting.value.delete(groupId)
    }
  }

  function deleteGroup(groupId: string): ActionResult<null> {
    if (!localOnly) return fail('Hãy xoá nhóm qua hộp thoại xác nhận.')
    const g = findGroup(groupId)
    if (!g) return fail('Không tìm thấy nhóm.')
    if (g.ownerId !== meId.value) return fail('Chỉ chủ nhóm mới xoá được nhóm.')
    const channelIds = new Set(g.channels.map((c) => c.id))
    state.value.groups = state.value.groups.filter((x) => x.id !== groupId)
    state.value.messages = state.value.messages.filter((m) => !channelIds.has(m.channelId))
    if (voice.value?.groupId === groupId) voice.value = null
    releaseProject(groupId)
    commit()
    return ok(null)
  }

  function isLeaving(groupId: string): boolean {
    return leaving.value.has(groupId)
  }

  async function leaveFromForm(groupId: string): Promise<ActionResult<null>> {
    if (localOnly) return leaveGroup(groupId)
    const g = findGroup(groupId)
    if (!g || !/^[1-9]\d*$/.test(groupId)) return fail('Không tìm thấy nhóm trên máy chủ.')
    if (g.ownerId === meId.value) return fail('Chủ nhóm không thể rời nhóm.')
    if (isLeaving(groupId)) return fail('Đang xử lý yêu cầu rời nhóm.')

    const { signal } = leaveSession
    leaving.value.add(groupId)
    try {
      await leaveProject(Number(groupId), signal)
      if (signal.aborted || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')

      // Chỉ dọn dữ liệu trên giao diện sau khi API xác nhận đã rời.
      const channelIds = new Set(g.channels.map(c => c.id))
      state.value.messages = state.value.messages.filter(m => !channelIds.has(m.channelId))
      for (const id of channelIds) {
        pendingTexts.delete(id)
        delete state.value.readState[id]
        delete typing.value[id]
      }
      if (voice.value?.groupId === groupId) voice.value = null
      // Watcher syncTaskProjects sẽ gỡ cả công việc của nhóm khỏi tài khoản này.
      state.value.groups = state.value.groups.filter(item => item.id !== groupId)
      return ok(null)
    } catch (error) {
      if (signal.aborted) return fail('Phiên đã thay đổi.')
      if (error instanceof ApiError) {
        if (error.status === 401) return fail('Phiên đã hết hạn. Hãy đăng nhập lại.')
        if (error.status === 409) return fail('Chủ nhóm không thể rời nhóm.')
        if (error.status === 403) return fail('Bạn không có quyền thực hiện thao tác này.')
      }
      return fail('Chưa xác nhận được kết quả rời nhóm. Hãy kiểm tra kết nối và nhấn F5.')
    } finally {
      if (!signal.aborted) leaving.value.delete(groupId)
    }
  }

  function leaveGroup(groupId: string): ActionResult<null> {
    if (!localOnly) return fail('Hãy rời nhóm qua hộp thoại xác nhận.')
    const g = findGroup(groupId)
    if (!g) return fail('Không tìm thấy nhóm.')
    if (g.ownerId === meId.value) return fail('Chủ nhóm không thể rời nhóm. Hãy xoá nhóm hoặc chuyển quyền sở hữu.')
    state.value.groups = state.value.groups.filter((x) => x.id !== groupId)
    if (voice.value?.groupId === groupId) voice.value = null
    releaseProject(groupId)
    commit()
    return ok(null)
  }

  /** Tham gia bằng mã mời: mã của nhóm khám phá hoặc mã do nhóm hiện có tạo ra. */
  function joinByCode(rawCode: string): ActionResult<Group> {
    const code = rawCode.trim().toUpperCase().replace(/^.*\//, '')
    if (!code) return fail('Vui lòng nhập mã mời.')
    const own = state.value.groups.find((g) => g.invites.some((i) => i.code === code))
    if (own) return fail(`Bạn đã là thành viên của “${own.name}”.`)
    const target = DISCOVER_GROUPS.find((d) => d.code === code)
    if (!target) return fail('Mã mời không hợp lệ hoặc đã hết hạn.')
    const id = `g-${target.code.toLowerCase()}`
    const existing = findGroup(id)
    if (existing) return fail(`Bạn đã là thành viên của “${existing.name}”.`)

    const roles = defaultRoles(id)
    const { categories, channels } = buildChannels(id, target.template)
    const now = new Date().toISOString()
    const [owner, ...rest] = target.memberIds
    const g: Group = {
      id,
      name: target.name,
      color: target.color,
      icon: null,
      description: target.description,
      ownerId: owner,
      createdAt: now,
      roles,
      categories,
      channels,
      members: [
        { userId: owner, roleIds: [roles[0].id], joinedAt: now, joinedVia: 'owner', timeoutUntil: null },
        ...rest.map((userId) => ({ userId, roleIds: [roles[1].id], joinedAt: now, joinedVia: 'invite' as const, timeoutUntil: null })),
        { userId: meId.value, roleIds: [], joinedAt: now, joinedVia: 'code', timeoutUntil: null },
        { userId: AI_BOT_ID, roleIds: [roles[2].id], joinedAt: now, joinedVia: 'added', timeoutUntil: null },
      ],
      invites: [],
      bans: [],
      auditLog: [],
      automod: { enabled: true, blockedWords: [], blockLinks: true, maxMentions: 5 },
      eventId: null,
      muted: false,
    }
    state.value.groups.push(g)
    ensureProject(g)
    const welcome = firstTextChannel(g)
    if (welcome) {
      const msg = newMessage(welcome.id, meId.value, `${personOf(meId.value).name} đã tham gia nhóm bằng mã mời.`, { system: true })
      state.value.messages.push(msg)
      state.value.readState[welcome.id] = msg.at
    }
    commit()
    return ok(g)
  }

  async function joinFromForm(rawCode: string): Promise<ActionResult<Group>> {
    if (localOnly) return joinByCode(rawCode)
    if (groupNotice.value) return fail(groupNotice.value)

    const code = rawCode.trim().replace(/[?#].*$/, '').replace(/\/+$/, '').replace(/^.*\//, '')
    if (!code) return fail('Vui lòng nhập mã mời.')

    const request = version
    let joined = false

    try {
      const res = await joinProjectInvite(code)
      if (request !== version) return fail('Tài khoản đã thay đổi.')

      if (res.alreadyMember) {
        const existing = findGroup(String(res.projectId))
        return fail(existing ? `Bạn đã là thành viên của “${existing.name}”.` : 'Bạn đã là thành viên của nhóm này.')
      }

      joined = true
      const detail = await getProject(res.projectId)

      if (request !== version || !detail.members.some((m) => m.userId === meId.value)) {
        return fail('Phiên đã thay đổi. Hãy tải lại trang.')
      }

      const group = replaceGroup(detail)
      void chatRealtime.invoke('JoinProject', detail.projectId)

      return ok(group)
    } catch (e) {
      console.error(e)
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      if (joined) {
        groupNotice.value = 'Đã tham gia nhóm nhưng chưa tải được. Nhấn F5, đừng gửi lại.'
        return fail(groupNotice.value)
      }
      if (e instanceof ApiError) {
        if (e.status === 401) return fail('Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại.')
        if (e.status === 403) return fail('Bạn đang bị cấm khỏi nhóm này hoặc không có quyền tham gia.')
        if (e.status === 400 || e.status === 404 || e.status === 409) return fail(e.message)
      }
      return fail('Không tham gia được nhóm. Hãy thử lại.')
    }
  }

  async function loadPublicGroups(signal?: AbortSignal): Promise<ActionResult<PublicProjectSummary[]>> {
    if (localOnly) return ok([])
    try {
      const list = await getPublicProjects(signal)
      return ok(list)
    } catch (error) {
      if (signal?.aborted) return fail('')
      if (error instanceof ApiError && error.status === 401) {
        return fail('Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại.')
      }
      return fail('Không tải được danh sách nhóm công khai.')
    }
  }

  async function joinPublicFromForm(projectId: number): Promise<ActionResult<Group>> {
    if (localOnly) return fail('Chức năng này chỉ hỗ trợ khi đã đăng nhập.')
    if (groupNotice.value === loadingGroups) return fail(groupNotice.value)
    if (!Number.isInteger(projectId) || projectId <= 0) return fail('Nhóm không hợp lệ.')

    const request = version
    let joined = false

    try {
      const res = await joinPublicProject(projectId)
      if (request !== version) return fail('Tài khoản đã thay đổi.')

      if (res.alreadyMember) {
        const existing = findGroup(String(res.projectId))
        if (existing) return fail(`Bạn đã là thành viên của “${existing.name}”.`)
      }

      joined = true
      const detail = await getProject(res.projectId)

      if (request !== version || !detail.members.some((m) => m.userId === meId.value)) {
        return fail('Phiên đã thay đổi. Hãy tải lại trang.')
      }

      const group = replaceGroup(detail)
      void chatRealtime.invoke('JoinProject', detail.projectId)

      return ok(group)
    } catch (e) {
      console.error(e)
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      if (joined) {
        groupNotice.value = 'Đã tham gia nhóm nhưng chưa tải được. Nhấn F5, đừng gửi lại.'
        return fail(groupNotice.value)
      }
      if (e instanceof ApiError) {
        if (e.status === 401) return fail('Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại.')
        if (e.status === 403) return fail('Bạn đang bị cấm khỏi nhóm này hoặc không có quyền tham gia.')
        if (e.status === 404 || e.status === 409) return fail(e.message)
      }
      return fail('Không tham gia được nhóm công khai. Hãy thử lại.')
    }
  }

  function cleanInviteCode(rawCode: string): string {
    return rawCode.trim().replace(/[?#].*$/, '').replace(/\/+$/, '').replace(/^.*\//, '')
  }

  async function previewInviteLink(rawCode: string, signal?: AbortSignal): Promise<ActionResult<InvitePreview>> {
    const code = cleanInviteCode(rawCode)
    if (!code) return fail('Liên kết mời không hợp lệ.')

    if (localOnly) {
      const own = state.value.groups.find((g) => g.invites.some((i) => i.code === code.toUpperCase()))
      if (own) {
        return ok({
          projectId: 0,
          name: own.name,
          description: own.description,
          color: own.color,
          memberCount: own.members.length,
          alreadyMember: true,
          expiresAt: own.invites.find((i) => i.code === code.toUpperCase())?.expiresAt ?? null,
        })
      }
      const target = DISCOVER_GROUPS.find((d) => d.code === code.toUpperCase())
      if (!target) return fail('Mã mời không hợp lệ hoặc đã hết hạn.')
      const existing = findGroup(`g-${target.code.toLowerCase()}`)
      return ok({
        projectId: 0,
        name: target.name,
        description: target.description,
        color: target.color,
        memberCount: existing ? existing.members.length : target.memberIds.length + 1,
        alreadyMember: !!existing,
        expiresAt: null,
      })
    }

    try {
      const info = await getInvitePreview(code, signal)
      return ok(info)
    } catch (error) {
      if (signal?.aborted) return fail('')
      if (error instanceof ApiError) {
        if (error.status === 401) return fail('Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại.')
        if (error.status === 403) return fail('Bạn đang bị cấm khỏi nhóm này hoặc không có quyền tham gia.')
        if (error.status === 400 || error.status === 404 || error.status === 409) return fail(error.message)
      }
      return fail('Không kiểm tra được liên kết mời. Hãy thử lại.')
    }
  }

  async function acceptInviteLink(rawCode: string): Promise<ActionResult<{ group: Group; alreadyMember: boolean }>> {
    const code = cleanInviteCode(rawCode)
    if (!code) return fail('Liên kết mời không hợp lệ.')

    if (localOnly) {
      const upper = code.toUpperCase()
      const own = state.value.groups.find((g) => g.invites.some((i) => i.code === upper))
      if (own) return ok({ group: own, alreadyMember: true })
      const existing = findGroup(`g-${code.toLowerCase()}`)
      if (existing) return ok({ group: existing, alreadyMember: true })
      const r = joinByCode(code)
      return r.ok ? ok({ group: r.value, alreadyMember: false }) : r
    }

    if (groupNotice.value === loadingGroups) return fail(groupNotice.value)
    const request = version
    let joined = false

    try {
      const res = await joinProjectInvite(code)
      if (request !== version) return fail('Tài khoản đã thay đổi.')

      if (res.alreadyMember) {
        const existing = findGroup(String(res.projectId))
        if (existing) return ok({ group: existing, alreadyMember: true })
      }

      joined = true
      const detail = await getProject(res.projectId)

      if (request !== version || !detail.members.some((m) => m.userId === meId.value)) {
        return fail('Phiên đã thay đổi. Hãy tải lại trang.')
      }

      const group = replaceGroup(detail)
      void chatRealtime.invoke('JoinProject', detail.projectId)

      return ok({ group, alreadyMember: res.alreadyMember })
    } catch (e) {
      console.error(e)
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      if (joined) {
        groupNotice.value = 'Đã tham gia nhóm nhưng chưa tải được. Nhấn F5, đừng gửi lại.'
        return fail(groupNotice.value)
      }
      if (e instanceof ApiError) {
        if (e.status === 401) return fail('Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại.')
        if (e.status === 403) return fail('Bạn đang bị cấm khỏi nhóm này hoặc không có quyền tham gia.')
        if (e.status === 400 || e.status === 404 || e.status === 409) return fail(e.message)
      }
      return fail('Không tham gia được nhóm. Hãy thử lại.')
    }
  }

  /* ----- Kênh ----- */

  /* ----- Kênh ----- */

  function createChannel(groupId: string, input: CreateChannelInput): ActionResult<Channel> {
    const g = findGroup(groupId)
    if (!g) return fail('Không tìm thấy nhóm.')
    if (!hasPerm(g, meId.value, 'MANAGE_CHANNELS')) return fail('Bạn không có quyền tạo kênh.')
    if (input.type === 'voice' && !FEATURES.voice) return fail(VOICE_SOON_MESSAGE)
    const name = normalizeChannelName(input.name, input.type)
    if (!name) return fail('Vui lòng nhập tên kênh hợp lệ.')
    if (g.channels.some((c) => c.name === name && c.type === input.type)) return fail('Đã có kênh trùng tên.')
    const categoryId = input.categoryId && g.categories.some((c) => c.id === input.categoryId) ? input.categoryId : null
    const channel: Channel = {
      id: uid('c'),
      name,
      type: input.type,
      categoryId,
      topic: input.topic?.trim() ?? '',
      private: !!input.private,
      allowedRoleIds: input.private ? [...(input.allowedRoleIds ?? [])] : [],
      aiAccess: input.type !== 'voice' && (input.aiAccess ?? true),
    }
    // Chèn sau kênh cuối cùng của danh mục để giữ thứ tự hiển thị
    const lastIndex = g.channels.map((c) => c.categoryId).lastIndexOf(categoryId)
    g.channels.splice(lastIndex === -1 ? g.channels.length : lastIndex + 1, 0, channel)
    audit(g, 'đã tạo kênh', channel.type === 'voice' ? channel.name : `#${channel.name}`, channel.type === 'voice' ? 'volume' : 'hash')
    state.value.readState[channel.id] = new Date().toISOString()
    commit()
    return ok(channel)
  }

  function updateChannel(groupId: string, channelId: string, patch: Partial<Omit<Channel, 'id' | 'type'>>): ActionResult<Channel> {
    const g = findGroup(groupId)
    const c = g?.channels.find((x) => x.id === channelId)
    if (!g || !c) return fail('Không tìm thấy kênh.')
    if (!hasPerm(g, meId.value, 'MANAGE_CHANNELS')) return fail('Bạn không có quyền sửa kênh.')
    if (patch.name !== undefined) {
      const name = normalizeChannelName(patch.name, c.type)
      if (!name) return fail('Vui lòng nhập tên kênh hợp lệ.')
      patch = { ...patch, name }
    }
    Object.assign(c, patch)
    if (!c.private) c.allowedRoleIds = []
    audit(g, 'đã cập nhật kênh', c.type === 'voice' ? c.name : `#${c.name}`, 'settings')
    commit()
    return ok(c)
  }

  function deleteChannel(groupId: string, channelId: string): ActionResult<null> {
    const g = findGroup(groupId)
    const c = g?.channels.find((x) => x.id === channelId)
    if (!g || !c) return fail('Không tìm thấy kênh.')
    if (!hasPerm(g, meId.value, 'MANAGE_CHANNELS')) return fail('Bạn không có quyền xoá kênh.')
    if (g.channels.filter((x) => x.type !== 'voice').length <= 1 && c.type !== 'voice') return fail('Nhóm cần ít nhất một kênh văn bản.')
    g.channels = g.channels.filter((x) => x.id !== channelId)
    state.value.messages = state.value.messages.filter((m) => m.channelId !== channelId)
    if (voice.value?.channelId === channelId) voice.value = null
    audit(g, 'đã xoá kênh', c.type === 'voice' ? c.name : `#${c.name}`, 'trash')
    commit()
    return ok(null)
  }

  function apiActionError(error: unknown, fallback: string): string {
    if (error instanceof ApiError) {
      if (error.status === 401) return 'Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại.'
      if (error.status === 403 || error.status === 400 || error.status === 404 || error.status === 409) {
        return error.message || fallback
      }
    }
    return fallback
  }

  async function refreshGroup(groupId: string): Promise<ActionResult<Group>> {
    if (localOnly) {
      const g = findGroup(groupId)
      return g ? ok(g) : fail('Không tìm thấy nhóm.')
    }
    if (!/^[1-9]\d*$/.test(groupId)) return fail('Mã nhóm không hợp lệ.')
    const request = version
    try {
      const detail = await getProject(Number(groupId))
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      if (!detail.members.some((m) => m.userId === meId.value)) {
        state.value.groups = state.value.groups.filter((x) => x.id !== groupId)
        return fail('Bạn không còn là thành viên của nhóm này.')
      }
      return ok(replaceGroup(detail))
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      if (e instanceof ApiError && e.status === 404) {
        state.value.groups = state.value.groups.filter((x) => x.id !== groupId)
      }
      return fail(apiActionError(e, 'Không tải lại được thông tin nhóm.'))
    }
  }

  function createCategory(groupId: string, name: string): ActionResult<string> {
    const g = findGroup(groupId)
    if (!g) return fail('Không tìm thấy nhóm.')
    if (!hasPerm(g, meId.value, 'MANAGE_CHANNELS')) return fail('Bạn không có quyền tạo danh mục.')
    const clean = name.trim()
    if (!clean) return fail('Vui lòng nhập tên danh mục.')
    const id = uid('cat')
    g.categories.push({ id, name: clean })
    commit()
    return ok(id)
  }

  async function createCategoryFromForm(groupId: string, name: string): Promise<ActionResult<string>> {
    if (localOnly) return createCategory(groupId, name)
    const g = findGroup(groupId)
    if (!g || !/^[1-9]\d*$/.test(groupId)) return fail('Không tìm thấy nhóm.')
    if (!hasPerm(g, meId.value, 'MANAGE_CHANNELS')) return fail('Bạn không có quyền tạo danh mục.')
    const clean = name.trim()
    if (!clean || clean.length > 30) return fail('Tên danh mục cần từ 1 đến 30 ký tự.')

    const request = version
    try {
      const created = await createProjectCategory(Number(groupId), clean)
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      const id = String(created.categoryId)
      if (!g.categories.some((c) => c.id === id)) g.categories.push({ id, name: created.name })
      return ok(id)
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      return fail(apiActionError(e, 'Không tạo được danh mục. Hãy thử lại.'))
    }
  }

  async function createChannelFromForm(groupId: string, input: CreateChannelInput): Promise<ActionResult<Channel>> {
    if (localOnly) return createChannel(groupId, input)
    const g = findGroup(groupId)
    if (!g || !/^[1-9]\d*$/.test(groupId)) return fail('Không tìm thấy nhóm.')
    if (!hasPerm(g, meId.value, 'MANAGE_CHANNELS')) return fail('Bạn không có quyền tạo kênh.')
    if (input.type === 'voice' && !FEATURES.voice) return fail(VOICE_SOON_MESSAGE)
    const name = normalizeChannelName(input.name, input.type)
    if (!name) return fail('Vui lòng nhập tên kênh hợp lệ.')
    if (g.channels.some((c) => c.name === name && c.type === input.type)) return fail('Đã có kênh trùng tên.')

    const categoryId = input.categoryId && /^\d+$/.test(input.categoryId) ? Number(input.categoryId) : null
    const allowedRoleIds = input.private
      ? (input.allowedRoleIds ?? []).filter((id) => /^\d+$/.test(id)).map(Number)
      : []

    const request = version
    try {
      const created = await createProjectChannel(Number(groupId), {
        name,
        type: input.type,
        categoryId,
        topic: input.topic?.trim() ?? '',
        isPrivate: !!input.private,
        allowedRoleIds,
        aiAccess: input.type !== 'voice' && (input.aiAccess ?? true),
      })
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      const channel: Channel = {
        id: String(created.channelId),
        name: created.name,
        type: created.type === 'announcement' || created.type === 'voice' ? created.type : 'text',
        categoryId: created.categoryId ? String(created.categoryId) : null,
        topic: created.topic ?? '',
        private: !!created.isPrivate,
        allowedRoleIds: (created.allowedRoleIds ?? []).map(String),
        aiAccess: !!created.aiAccess,
      }
      const lastIndex = g.channels.map((c) => c.categoryId).lastIndexOf(channel.categoryId)
      g.channels.splice(lastIndex === -1 ? g.channels.length : lastIndex + 1, 0, channel)
      state.value.readState[channel.id] = new Date().toISOString()
      return ok(channel)
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      return fail(apiActionError(e, 'Không tạo được kênh. Hãy thử lại.'))
    }
  }

  async function updateChannelFromForm(
    groupId: string,
    channelId: string,
    patch: Partial<Omit<Channel, 'id' | 'type'>>,
  ): Promise<ActionResult<Channel>> {
    if (localOnly) return updateChannel(groupId, channelId, patch)
    const g = findGroup(groupId)
    const c = g?.channels.find((x) => x.id === channelId)
    if (!g || !c || !/^[1-9]\d*$/.test(groupId) || !/^[1-9]\d*$/.test(channelId)) {
      return fail('Không tìm thấy kênh.')
    }
    if (!hasPerm(g, meId.value, 'MANAGE_CHANNELS')) return fail('Bạn không có quyền sửa kênh.')

    const payload: {
      name?: string
      topic?: string
      isPrivate?: boolean
      allowedRoleIds?: number[]
      aiAccess?: boolean
      categoryId?: number | null
    } = {}

    if (patch.name !== undefined) {
      const cleanName = normalizeChannelName(patch.name, c.type)
      if (!cleanName) return fail('Vui lòng nhập tên kênh hợp lệ.')
      payload.name = cleanName
    }
    if (patch.topic !== undefined) payload.topic = patch.topic.trim()
    if (patch.private !== undefined) payload.isPrivate = patch.private
    if (patch.allowedRoleIds !== undefined) {
      payload.allowedRoleIds = patch.allowedRoleIds.filter((id) => /^\d+$/.test(id)).map(Number)
    }
    if (patch.aiAccess !== undefined) payload.aiAccess = patch.aiAccess
    if (patch.categoryId !== undefined) {
      payload.categoryId = patch.categoryId && /^\d+$/.test(patch.categoryId) ? Number(patch.categoryId) : null
    }

    const request = version
    try {
      const updated = await updateProjectChannel(Number(groupId), Number(channelId), payload)
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      c.name = updated.name
      c.topic = updated.topic ?? ''
      c.private = !!updated.isPrivate
      c.allowedRoleIds = (updated.allowedRoleIds ?? []).map(String)
      c.aiAccess = !!updated.aiAccess
      c.categoryId = updated.categoryId ? String(updated.categoryId) : null
      return ok(c)
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      return fail(apiActionError(e, 'Không lưu được kênh. Hãy thử lại.'))
    }
  }

  async function deleteChannelFromForm(groupId: string, channelId: string): Promise<ActionResult<null>> {
    if (localOnly) return deleteChannel(groupId, channelId)
    const g = findGroup(groupId)
    const c = g?.channels.find((x) => x.id === channelId)
    if (!g || !c || !/^[1-9]\d*$/.test(groupId) || !/^[1-9]\d*$/.test(channelId)) {
      return fail('Không tìm thấy kênh.')
    }
    if (!hasPerm(g, meId.value, 'MANAGE_CHANNELS')) return fail('Bạn không có quyền xoá kênh.')
    if (g.channels.filter((x) => x.type !== 'voice').length <= 1 && c.type !== 'voice') {
      return fail('Nhóm cần ít nhất một kênh văn bản.')
    }

    const request = version
    try {
      await deleteProjectChannel(Number(groupId), Number(channelId))
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      g.channels = g.channels.filter((x) => x.id !== channelId)
      state.value.messages = state.value.messages.filter((m) => m.channelId !== channelId)
      pendingTexts.delete(channelId)
      delete state.value.readState[channelId]
      delete typing.value[channelId]
      if (voice.value?.channelId === channelId) voice.value = null
      return ok(null)
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      return fail(apiActionError(e, 'Không xoá được kênh. Hãy thử lại.'))
    }
  }

  /* ----- Tin nhắn ----- */

  interface SendOptions {
    replyToId?: string | null
    threadParentId?: string | null
    attachments?: Attachment[]
    autoReply?: boolean
  }

  function canPost(groupId: string, channelId: string): ActionResult<null> {
    const g = findGroup(groupId)
    const c = g?.channels.find((x) => x.id === channelId)
    if (!g || !c) return fail('Không tìm thấy kênh.')
    const me = findMember(g, meId.value)
    if (!me) return fail('Bạn không còn là thành viên của nhóm.')
    if (!canSee(g, c, meId.value)) return fail('Bạn không có quyền xem kênh này.')
    if (isTimedOut(me)) return fail('Bạn đang bị tạm khoá chat trong nhóm này.')
    if (!hasPerm(g, meId.value, 'SEND_MESSAGES')) return fail('Bạn không có quyền gửi tin nhắn.')
    if (c.type === 'announcement' && !hasPerm(g, meId.value, 'MANAGE_CHANNELS')) return fail('Chỉ người quản lý kênh mới đăng được thông báo.')
    return ok(null)
  }

  function validateMessage(groupId: string, channelId: string, rawText: string, opts: SendOptions) {
    const allowed = canPost(groupId, channelId)
    if (!allowed.ok) return allowed
    const g = findGroup(groupId)!
    const c = g.channels.find((x) => x.id === channelId)!
    const text = rawText.trim()
    const attachments = opts.attachments ?? []
    if (!text && !attachments.length) return fail('Tin nhắn trống.')
    if (text.length > 2000) return fail('Tin nhắn tối đa 2000 ký tự.')
    if (attachments.length && !hasPerm(g, meId.value, 'ATTACH_FILES')) return fail('Bạn không có quyền đính kèm tệp.')
    if (text.includes('@everyone') && !hasPerm(g, meId.value, 'MENTION_EVERYONE')) return fail('Bạn không có quyền nhắc @everyone.')

    // Tự động kiểm duyệt
    const mod = g.automod
    if (mod.enabled) {
      const lower = text.toLocaleLowerCase('vi')
      const word = mod.blockedWords.find((w) => w && lower.includes(w.toLocaleLowerCase('vi')))
      if (word) return fail(`Tin nhắn bị chặn bởi bộ lọc: chứa từ “${word}”.`)
      if (mod.blockLinks && /(https?:\/\/|www\.)\S+/i.test(text)) return fail('Nhóm này không cho phép gửi liên kết.')
      const mentionCount = (text.match(/@\S/g) ?? []).length
      if (mentionCount > mod.maxMentions) return fail(`Tối đa ${mod.maxMentions} lượt nhắc trong một tin.`)
    }
     return ok({ g, c, text, attachments })
  }

  function notifyTyping(groupId: string, channelId: string, isTyping: boolean): void {
    if (localOnly || !isApiChannel(groupId, channelId)) return
    const gid = Number(groupId)
    const cid = Number(channelId)
    if (!isTyping) {
      typingLastSent.delete(channelId)
      void chatRealtime.invoke('SetTyping', gid, cid, false)
      return
    }
    const now = Date.now()
    if (now - (typingLastSent.get(channelId) ?? 0) < 2500) return
    typingLastSent.set(channelId, now)
    void chatRealtime.invoke('SetTyping', gid, cid, true)
  }

    async function sendFromComposer(
      groupId: string, channelId: string, rawText: string, opts: SendOptions = {}
    ): Promise<ActionResult<Message>> {
      if (localOnly) return sendMessage(groupId, channelId, rawText, opts)
      const checked = validateMessage(groupId, channelId, rawText, opts)
      if (!checked.ok) return checked
      if (!isApiChannel(groupId, channelId)) {
        return fail('Kênh này chưa được lưu trên máy chủ.')
      }

      const replyToId = opts.replyToId && /^\d+$/.test(opts.replyToId) ? Number(opts.replyToId) : null
      const threadParentId = opts.threadParentId && /^\d+$/.test(opts.threadParentId) ? Number(opts.threadParentId) : null
      const attached = checked.value.attachments
      const files = attached.map((a) => a.file).filter((f): f is File => f instanceof File)
      if (attached.length && !files.length) {
        return fail('Không đọc được tệp đính kèm. Hãy chọn lại tệp.')
      }

      const session = version
      const content = checked.value.text
      const signature = JSON.stringify({
        content,
        replyToId,
        threadParentId,
        files: files.map((f) => `${f.name}:${f.size}:${f.lastModified}`),
      })
      let request = pendingTexts.get(channelId)
      if (!request || request.signature !== signature) {
        request = { signature, clientRequestId: crypto.randomUUID() }
        pendingTexts.set(channelId, request)
      }
      try {
        notifyTyping(groupId, channelId, false)
        const row = files.length
          ? await postChannelMessageWithFiles(Number(groupId), Number(channelId), {
              content,
              clientRequestId: request.clientRequestId,
              replyToId,
              threadParentId,
              files,
            })
          : await postChannelMessage(Number(groupId), Number(channelId), {
              content,
              clientRequestId: request.clientRequestId,
              replyToId,
              threadParentId,
            })
        if (session !== version || row.authorId !== meId.value) return fail('Tài khoản đã thay đổi.')
        if (!canSeeChannel(groupId, channelId)) return fail('Bạn không còn quyền xem kênh này.')
        if (pendingTexts.get(channelId) === request) pendingTexts.delete(channelId)
        const saved = toApiMessage(row)
        upsertChannelMessage(saved)
        if (!saved.threadParentId && saved.at > (state.value.readState[channelId] ?? '')) {
          state.value.readState[channelId] = saved.at
        }
        // Trợ lý AI: gọi bằng @AI TaskFlow hoặc nhắn trong kênh AI
        const { g, c } = checked.value
        if (aiAllowed(g, c) && (AI_MENTION.test(content) || isAIChannel(c))) scheduleAIReply(g, c, content, saved.threadParentId ?? null)
        return ok(saved)
      } catch (error) {
        if (error instanceof ApiError) {
          if (error.status === 400) return fail(error.message)
          if (error.status === 401) return fail('Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại.')
          if (error.status === 413) return fail('Tổng dung lượng tệp vượt quá giới hạn cho phép.')
          if (error.status === 403 || error.status === 404) {
            void refreshGroup(groupId)
            return fail(error.message || 'Bạn không thể gửi tin vào kênh này.')
          }
        }
        return fail('Chưa xác nhận gửi thành công. Hãy thử gửi lại.')
      }
    }

    function sendMessage(groupId: string, channelId: string, rawText: string, opts: SendOptions = {}): ActionResult<Message> {
      const checked = validateMessage(groupId, channelId, rawText, opts)
      if (!checked.ok) return checked
      const { g, c, text, attachments } = checked.value
      const message = newMessage(channelId, meId.value, text, {
      replyToId: opts.replyToId ?? null,
      threadParentId: opts.threadParentId ?? null,
      attachments,
    })
    state.value.messages.push(message)
    markRead(channelId)
    commit()

    const aiMember = findMember(g, AI_BOT_ID)
    if (opts.autoReply !== false && aiMember && c.aiAccess && hasPerm(g, meId.value, 'USE_AI') && (AI_MENTION.test(text) || isAIChannel(c))) {
      scheduleAIReply(g, c, text, opts.threadParentId ?? null)
    }
    return ok(message)
  }

  /** Khung chat đơn giản chỉ gửi văn bản, không kích hoạt trợ lý AI. */
  function sendTextMessage(groupId: string, channelId: string, text: string): ActionResult<Message> {
    return sendMessage(groupId, channelId, text, { autoReply: false })
  }

  function editMessage(messageId: string, text: string): ActionResult<Message> {
    const m = findMessage(messageId)
    if (!m) return fail('Không tìm thấy tin nhắn.')
    if (m.authorId !== meId.value) return fail('Bạn chỉ sửa được tin của mình.')
    const clean = text.trim()
    if (!clean) return fail('Tin nhắn trống.')
    m.text = clean
    m.edited = true
    commit()
    return ok(m)
  }

  async function editMessageFromForm(
    groupId: string,
    channelId: string,
    messageId: string,
    text: string,
  ): Promise<ActionResult<Message>> {
    if (localOnly) return editMessage(messageId, text)
    if (!isApiChannel(groupId, channelId) || !/^\d+$/.test(messageId)) return editMessage(messageId, text)
    const m = findMessage(messageId)
    if (!m) return fail('Không tìm thấy tin nhắn.')
    if (m.authorId !== meId.value) return fail('Bạn chỉ sửa được tin của mình.')
    const clean = text.trim()
    if (!clean || clean.length > 2000) return fail('Tin nhắn cần từ 1 đến 2000 ký tự.')

    const request = version
    try {
      const updated = await updateChannelMessage(Number(groupId), Number(channelId), Number(messageId), clean)
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      const mapped = toApiMessage(updated)
      upsertChannelMessage(mapped)
      return ok(mapped)
    } catch (e) {
      return fail(apiActionError(e, 'Không sửa được tin nhắn. Hãy thử lại.'))
    }
  }

  function groupOfChannel(channelId: string): Group | undefined {
    return state.value.groups.find((g) => g.channels.some((c) => c.id === channelId))
  }

  function canModerateMessage(message: Message): boolean {
    const g = groupOfChannel(message.channelId)
    return message.authorId === meId.value || (!!g && hasPerm(g, meId.value, 'MANAGE_CHANNELS'))
  }

  function deleteMessage(messageId: string): ActionResult<null> {
    const m = findMessage(messageId)
    if (!m) return fail('Không tìm thấy tin nhắn.')
    if (!canModerateMessage(m)) return fail('Bạn không có quyền xoá tin nhắn này.')
    state.value.messages = state.value.messages.filter((x) => x.id !== messageId && x.threadParentId !== messageId)
    commit()
    return ok(null)
  }

  async function deleteMessageFromForm(
    groupId: string,
    channelId: string,
    messageId: string,
  ): Promise<ActionResult<null>> {
    if (localOnly) return deleteMessage(messageId)
    if (!isApiChannel(groupId, channelId) || !/^\d+$/.test(messageId)) return deleteMessage(messageId)
    const m = findMessage(messageId)
    if (!m) return fail('Không tìm thấy tin nhắn.')
    if (!canModerateMessage(m)) return fail('Bạn không có quyền xoá tin nhắn này.')

    const request = version
    try {
      await deleteChannelMessage(Number(groupId), Number(channelId), Number(messageId))
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      state.value.messages = state.value.messages.filter((x) => x.id !== messageId && x.threadParentId !== messageId)
      return ok(null)
    } catch (e) {
      return fail(apiActionError(e, 'Không xoá được tin nhắn.'))
    }
  }

  function togglePin(messageId: string): ActionResult<boolean> {
    const m = findMessage(messageId)
    if (!m) return fail('Không tìm thấy tin nhắn.')
    if (!canModerateMessage(m)) return fail('Bạn không có quyền ghim tin nhắn này.')
    m.pinned = !m.pinned
    commit()
    return ok(m.pinned)
  }

  async function togglePinFromForm(
    groupId: string,
    channelId: string,
    messageId: string,
  ): Promise<ActionResult<boolean>> {
    if (localOnly) return togglePin(messageId)
    if (!isApiChannel(groupId, channelId) || !/^\d+$/.test(messageId)) return togglePin(messageId)
    const m = findMessage(messageId)
    if (!m) return fail('Không tìm thấy tin nhắn.')
    if (!canModerateMessage(m)) return fail('Bạn không có quyền ghim tin nhắn này.')

    const request = version
    try {
      const res = await setChannelMessagePin(Number(groupId), Number(channelId), Number(messageId), !m.pinned)
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      m.pinned = res.pinned
      return ok(res.pinned)
    } catch (e) {
      return fail(apiActionError(e, 'Không cập nhật được trạng thái ghim.'))
    }
  }

  function toggleReaction(messageId: string, emoji: string): void {
    const m = findMessage(messageId)
    if (!m) return
    const reaction = m.reactions.find((r) => r.emoji === emoji)
    if (!reaction) m.reactions.push({ emoji, userIds: [meId.value] })
    else if (reaction.userIds.includes(meId.value)) {
      reaction.userIds = reaction.userIds.filter((x) => x !== meId.value)
      if (!reaction.userIds.length) m.reactions = m.reactions.filter((r) => r !== reaction)
    } else reaction.userIds.push(meId.value)
    commit()
  }

  async function toggleReactionFromForm(
    groupId: string,
    channelId: string,
    messageId: string,
    emoji: string,
  ): Promise<ActionResult<null>> {
    if (localOnly || !isApiChannel(groupId, channelId) || !/^\d+$/.test(messageId)) {
      toggleReaction(messageId, emoji)
      return ok(null)
    }
    const m = findMessage(messageId)
    if (!m) return fail('Không tìm thấy tin nhắn.')

    const request = version
    try {
      const res = await toggleChannelMessageReaction(Number(groupId), Number(channelId), Number(messageId), emoji)
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      m.reactions = res.reactions.map((r) => ({ emoji: r.emoji, userIds: [...r.userIds] }))
      return ok(null)
    } catch (e) {
      return fail(apiActionError(e, 'Không cập nhật được biểu cảm.'))
    }
  }

  async function fetchAttachmentBlob(
    groupId: string,
    channelId: string,
    attachmentId: string,
    signal?: AbortSignal,
  ): Promise<Blob | null> {
    if (localOnly || !isApiChannel(groupId, channelId) || !/^\d+$/.test(attachmentId)) return null
    return fetchChannelAttachmentBlob(Number(groupId), Number(channelId), Number(attachmentId), signal)
  }

  async function downloadAttachment(groupId: string, channelId: string, file: Attachment): Promise<ActionResult<null>> {
    if (file.file instanceof File) {
      const url = URL.createObjectURL(file.file)
      triggerBlobDownload(url, file.name)
      return ok(null)
    }
    if (!file.id || !/^\d+$/.test(file.id)) return fail('Tệp đính kèm này chỉ là dữ liệu mẫu.')
    try {
      const blob = await fetchChannelAttachmentBlob(Number(groupId), Number(channelId), Number(file.id))
      const url = URL.createObjectURL(blob)
      triggerBlobDownload(url, file.name)
      return ok(null)
    } catch (e) {
      return fail(apiActionError(e, 'Không tải xuống được tệp đính kèm.'))
    }
  }

  function triggerBlobDownload(url: string, filename: string): void {
    const a = document.createElement('a')
    a.href = url
    a.download = filename
    document.body.appendChild(a)
    a.click()
    a.remove()
    setTimeout(() => URL.revokeObjectURL(url), 10_000)
  }

  function pinnedMessages(channelId: string): Message[] {
    return state.value.messages.filter((m) => m.channelId === channelId && m.pinned)
  }

  /** Biến kế hoạch của AI thành công việc thật trong mục Công việc. */
  function createPlanTasks(messageId: string): ActionResult<number> {
    const m = findMessage(messageId)
    if (!m || m.embed?.type !== 'plan') return fail('Không tìm thấy kế hoạch.')
    if (m.embed.createdTaskCount) return fail('Kế hoạch này đã được tạo công việc.')
    const g = groupOfChannel(m.channelId)
    if (!g || !hasPerm(g, meId.value, 'EDIT_TASKS')) return fail('Bạn không có quyền tạo công việc.')
    const { addTask } = useWorkspace()
    const projectId = ensureProject(g).id
    for (const item of m.embed.items) addTask({ title: item.title, projectId, priority: item.priority, due: item.due, assigneeId: null })
    m.embed.createdTaskCount = m.embed.items.length
    audit(g, 'đã tạo công việc từ kế hoạch AI', m.embed.title, 'check-square')
    commit()
    return ok(m.embed.items.length)
  }

  /** Đăng thẻ sự kiện (từ Lịch) vào kênh chung của nhóm. */
  function postEventCard(groupId: string, event: { id: string; title: string; date: string; start: string; end: string }): void {
    const g = findGroup(groupId)
    const c = g && firstTextChannel(g)
    if (!c) return
    state.value.messages.push(
      newMessage(c.id, AI_BOT_ID, 'Sự kiện mới đã được thêm vào Lịch của nhóm:', {
        embed: { type: 'event', eventId: event.id, title: event.title, date: event.date, start: event.start, end: event.end },
      }),
    )
    commit()
  }

  /** Gửi thẻ công việc (từ mục Công việc) vào kênh chung của nhóm. Trả về kênh đã gửi. */
  function postTaskCard(groupId: string, card: { title: string; status: string; due: string; note?: string }): ActionResult<Channel> {
    const g = findGroup(groupId)
    const c = g && firstTextChannel(g)
    if (!g || !c) return fail('Nhóm không có kênh văn bản để gửi.')
    if (!hasPerm(g, meId.value, 'SEND_MESSAGES') || isTimedOut(findMember(g, meId.value))) return fail('Bạn không có quyền gửi tin trong nhóm này.')
    const msg = newMessage(c.id, meId.value, card.note ?? 'Mình chia sẻ công việc này với nhóm:', {
      embed: { type: 'task', title: card.title, status: card.status, due: card.due },
    })
    state.value.messages.push(msg)
    state.value.readState[c.id] = msg.at
    commit()
    return ok(c)
  }

  /* ----- Vai trò ----- */

  /** Có thể chỉnh vai trò này không: cần MANAGE_ROLES và vai trò phải thấp hơn vai trò cao nhất của mình. */
  function canManageRole(groupId: string, roleId: string): boolean {
    const g = findGroup(groupId)
    if (!g || !hasPerm(g, meId.value, 'MANAGE_ROLES')) return false
    return rolePosition(g, roleId) > topPosition(g, meId.value)
  }

  function createRole(groupId: string, input: Partial<Pick<Role, 'name' | 'color' | 'permissions'>> = {}): ActionResult<Role> {
    const g = findGroup(groupId)
    if (!g) return fail('Không tìm thấy nhóm.')
    if (!hasPerm(g, meId.value, 'MANAGE_ROLES')) return fail('Bạn không có quyền tạo vai trò.')
    const role: Role = {
      id: uid('r'),
      name: input.name?.trim() || 'Vai trò mới',
      color: input.color ?? '#94a4bf',
      permissions: [...(input.permissions ?? ['VIEW_CHANNELS', 'SEND_MESSAGES'])],
      hoist: false,
      mentionable: true,
    }
    // Vai trò mới nằm ngay trên @everyone (và dưới các vai trò của bot)
    const defaultIndex = g.roles.findIndex((r) => r.isDefault)
    g.roles.splice(defaultIndex === -1 ? g.roles.length : defaultIndex, 0, role)
    audit(g, 'đã tạo vai trò', role.name, 'shield')
    commit()
    return ok(role)
  }

  function updateRole(groupId: string, roleId: string, patch: Partial<Omit<Role, 'id' | 'isDefault' | 'managed'>>): ActionResult<Role> {
    const g = findGroup(groupId)
    const role = g?.roles.find((r) => r.id === roleId)
    if (!g || !role) return fail('Không tìm thấy vai trò.')
    if (!canManageRole(groupId, roleId)) return fail('Bạn chỉ chỉnh được vai trò thấp hơn vai trò cao nhất của mình.')
    if (patch.name !== undefined) {
      const name = patch.name.trim()
      if (!name) return fail('Tên vai trò không được trống.')
      if (role.isDefault && name !== role.name) return fail('Không thể đổi tên @everyone.')
      patch = { ...patch, name }
    }
    if (patch.permissions?.includes('ADMINISTRATOR') && !hasPerm(g, meId.value, 'ADMINISTRATOR')) {
      return fail('Chỉ quản trị viên mới cấp được quyền Quản trị viên.')
    }
    Object.assign(role, patch)
    if (patch.permissions) role.permissions = [...patch.permissions]
    audit(g, 'đã cập nhật vai trò', role.name, 'shield')
    commit()
    return ok(role)
  }

  function deleteRole(groupId: string, roleId: string): ActionResult<null> {
    const g = findGroup(groupId)
    const role = g?.roles.find((r) => r.id === roleId)
    if (!g || !role) return fail('Không tìm thấy vai trò.')
    if (role.isDefault || role.managed) return fail('Không thể xoá vai trò hệ thống.')
    if (!canManageRole(groupId, roleId)) return fail('Bạn không có quyền xoá vai trò này.')
    g.roles = g.roles.filter((r) => r.id !== roleId)
    for (const m of g.members) m.roleIds = m.roleIds.filter((id) => id !== roleId)
    for (const c of g.channels) c.allowedRoleIds = c.allowedRoleIds.filter((id) => id !== roleId)
    audit(g, 'đã xoá vai trò', role.name, 'trash')
    commit()
    return ok(null)
  }

  /** Đổi thứ tự vai trò (-1: lên, +1: xuống). @everyone luôn ở cuối. */
  function moveRole(groupId: string, roleId: string, direction: -1 | 1): ActionResult<null> {
    const g = findGroup(groupId)
    if (!g) return fail('Không tìm thấy nhóm.')
    const index = g.roles.findIndex((r) => r.id === roleId)
    const target = index + direction
    const other = g.roles[target]
    if (index === -1 || !other || other.isDefault || g.roles[index].isDefault) return fail('Không thể di chuyển vai trò.')
    if (!canManageRole(groupId, roleId) || !canManageRole(groupId, other.id)) return fail('Bạn không thể vượt quá vai trò cao nhất của mình.')
    ;[g.roles[index], g.roles[target]] = [other, g.roles[index]]
    commit()
    return ok(null)
  }

  function toggleMemberRole(groupId: string, userId: string, roleId: string): ActionResult<boolean> {
    const g = findGroup(groupId)
    const m = g && findMember(g, userId)
    const role = g?.roles.find((r) => r.id === roleId)
    if (!g || !m || !role) return fail('Không tìm thấy thành viên hoặc vai trò.')
    if (role.isDefault || role.managed) return fail('Vai trò này được quản lý tự động.')
    if (!canManageRole(groupId, roleId)) return fail('Bạn không có quyền gán vai trò này.')
    const has = m.roleIds.includes(roleId)
    m.roleIds = has ? m.roleIds.filter((id) => id !== roleId) : [...m.roleIds, roleId]
    audit(g, has ? `đã gỡ vai trò ${role.name} khỏi` : `đã gán vai trò ${role.name} cho`, personOf(userId).name, 'shield')
    commit()
    return ok(!has)
  }

  async function createRoleFromForm(
    groupId: string,
    input: Partial<Pick<Role, 'name' | 'color' | 'permissions'>> = {},
  ): Promise<ActionResult<Role>> {
    if (localOnly) return createRole(groupId, input)
    const g = findGroup(groupId)
    if (!g || !/^[1-9]\d*$/.test(groupId)) return fail('Không tìm thấy nhóm.')
    if (!hasPerm(g, meId.value, 'MANAGE_ROLES')) return fail('Bạn không có quyền tạo vai trò.')

    const request = version
    try {
      const created = await createProjectRole(Number(groupId), {
        name: input.name?.trim() || 'Vai trò mới',
        color: input.color ?? '#94a4bf',
        permissions: [...(input.permissions ?? ['VIEW_CHANNELS', 'SEND_MESSAGES'])],
        hoist: false,
        mentionable: true,
      })
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      const role = toRole(created)
      const defaultIndex = g.roles.findIndex((r) => r.isDefault)
      g.roles.splice(defaultIndex === -1 ? g.roles.length : defaultIndex, 0, role)
      return ok(role)
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      return fail(apiActionError(e, 'Không tạo được vai trò. Hãy thử lại.'))
    }
  }

  async function updateRoleFromForm(
    groupId: string,
    roleId: string,
    patch: { name: string; color: string; permissions: Permission[]; hoist: boolean; mentionable: boolean },
  ): Promise<ActionResult<Role>> {
    if (localOnly) return updateRole(groupId, roleId, patch)
    const g = findGroup(groupId)
    const role = g?.roles.find((r) => r.id === roleId)
    if (!g || !role || !/^[1-9]\d*$/.test(groupId) || !/^[1-9]\d*$/.test(roleId)) {
      return fail('Không tìm thấy vai trò.')
    }
    if (!canManageRole(groupId, roleId)) {
      return fail('Bạn chỉ chỉnh được vai trò thấp hơn vai trò cao nhất của mình.')
    }
    const name = patch.name.trim()
    if (!name) return fail('Tên vai trò không được trống.')
    if (role.isDefault && name !== role.name) return fail('Không thể đổi tên @everyone.')
    if (patch.permissions.includes('ADMINISTRATOR') && !hasPerm(g, meId.value, 'ADMINISTRATOR')) {
      return fail('Chỉ quản trị viên mới cấp được quyền Quản trị viên.')
    }

    const request = version
    try {
      const updated = await updateProjectRole(Number(groupId), Number(roleId), {
        name,
        color: patch.color,
        permissions: [...patch.permissions],
        hoist: patch.hoist,
        mentionable: patch.mentionable,
      })
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      Object.assign(role, toRole(updated))
      return ok(role)
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      return fail(apiActionError(e, 'Không lưu được vai trò. Hãy thử lại.'))
    }
  }

  async function moveRoleFromForm(groupId: string, roleId: string, direction: -1 | 1): Promise<ActionResult<null>> {
    if (localOnly) return moveRole(groupId, roleId, direction)
    const g = findGroup(groupId)
    if (!g || !/^[1-9]\d*$/.test(groupId) || !/^[1-9]\d*$/.test(roleId)) return fail('Không tìm thấy vai trò.')
    const index = g.roles.findIndex((r) => r.id === roleId)
    const target = index + direction
    const other = g.roles[target]
    if (index === -1 || !other || other.isDefault || g.roles[index].isDefault) {
      return fail('Không thể di chuyển vai trò.')
    }
    if (!canManageRole(groupId, roleId) || !canManageRole(groupId, other.id)) {
      return fail('Bạn không thể vượt quá vai trò cao nhất của mình.')
    }

    const request = version
    try {
      const rows = await moveProjectRole(Number(groupId), Number(roleId), direction)
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      g.roles = rows.map(toRole)
      return ok(null)
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      return fail(apiActionError(e, 'Không đổi được vị trí vai trò. Hãy thử lại.'))
    }
  }

  async function deleteRoleFromForm(groupId: string, roleId: string): Promise<ActionResult<null>> {
    if (localOnly) return deleteRole(groupId, roleId)
    const g = findGroup(groupId)
    const role = g?.roles.find((r) => r.id === roleId)
    if (!g || !role || !/^[1-9]\d*$/.test(groupId) || !/^[1-9]\d*$/.test(roleId)) {
      return fail('Không tìm thấy vai trò.')
    }
    if (role.isDefault || role.managed) return fail('Không thể xoá vai trò hệ thống.')
    if (!canManageRole(groupId, roleId)) return fail('Bạn không có quyền xoá vai trò này.')

    const request = version
    try {
      await deleteProjectRole(Number(groupId), Number(roleId))
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      g.roles = g.roles.filter((r) => r.id !== roleId)
      for (const m of g.members) m.roleIds = m.roleIds.filter((id) => id !== roleId)
      for (const c of g.channels) c.allowedRoleIds = c.allowedRoleIds.filter((id) => id !== roleId)
      return ok(null)
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      return fail(apiActionError(e, 'Không xoá được vai trò. Hãy thử lại.'))
    }
  }

  async function toggleMemberRoleFromForm(
    groupId: string,
    userId: string,
    roleId: string,
  ): Promise<ActionResult<boolean>> {
    if (localOnly) return toggleMemberRole(groupId, userId, roleId)
    const g = findGroup(groupId)
    const m = g && findMember(g, userId)
    const role = g?.roles.find((r) => r.id === roleId)
    if (!g || !m || !role || !/^[1-9]\d*$/.test(groupId) || !/^[1-9]\d*$/.test(roleId)) {
      return fail('Không tìm thấy thành viên hoặc vai trò.')
    }
    if (role.isDefault || role.managed) return fail('Vai trò này được quản lý tự động.')
    if (!canManageRole(groupId, roleId)) return fail('Bạn không có quyền gán vai trò này.')

    const has = m.roleIds.includes(roleId)
    const request = version
    try {
      if (has) {
        await removeMemberRole(Number(groupId), Number(roleId), userId)
      } else {
        await assignMemberRole(Number(groupId), Number(roleId), userId)
      }
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      m.roleIds = has ? m.roleIds.filter((id) => id !== roleId) : [...m.roleIds, roleId]
      return ok(!has)
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      return fail(apiActionError(e, 'Không cập nhật được vai trò thành viên.'))
    }
  }

  /* ----- Thành viên ----- */

  /** Có thể quản lý (kick/ban/tạm khoá/biệt danh) người này không. */
  function canModerate(groupId: string, userId: string): boolean {
    const g = findGroup(groupId)
    if (!g || userId === meId.value || userId === g.ownerId || !findMember(g, userId)) return false
    if (!hasPerm(g, meId.value, 'MANAGE_MEMBERS')) return false
    return topPosition(g, userId) > topPosition(g, meId.value)
  }

  function addMembers(groupId: string, userIds: string[], via: JoinMethod = 'added'): ActionResult<number> {
    const g = findGroup(groupId)
    if (!g) return fail('Không tìm thấy nhóm.')
    if (!hasPerm(g, meId.value, 'MANAGE_MEMBERS')) return fail('Bạn không có quyền thêm thành viên.')
    const memberRole = g.roles.find((r) => r.name === 'Thành viên' && !r.isDefault)
    const now = new Date().toISOString()
    let added = 0
    for (const userId of new Set(userIds)) {
      if (findMember(g, userId) || userId === meId.value) continue
      g.bans = g.bans.filter((b) => b.userId !== userId)
      g.members.push({ userId, roleIds: memberRole ? [memberRole.id] : [], joinedAt: now, joinedVia: via, timeoutUntil: null })
      audit(g, 'đã thêm thành viên', personOf(userId).name, 'user-plus')
      added++
    }
    if (added) {
      const c = firstTextChannel(g)
      const names = userIds.filter((id) => id !== meId.value).map((id) => personOf(id).name)
      if (c) state.value.messages.push(newMessage(c.id, meId.value, `${names.join(', ')} đã được thêm vào nhóm.`, { system: true }))
    }
    commit()
    return ok(added)
  }

  function kickMember(groupId: string, userId: string): ActionResult<null> {
    const g = findGroup(groupId)
    if (!g || !canModerate(groupId, userId)) return fail('Bạn không có quyền mời thành viên này ra khỏi nhóm.')
    g.members = g.members.filter((m) => m.userId !== userId)
    audit(g, 'đã mời ra khỏi nhóm', personOf(userId).name, 'log-out')
    commit()
    return ok(null)
  }

  function banMember(groupId: string, userId: string, reason = ''): ActionResult<null> {
    const g = findGroup(groupId)
    if (!g || !canModerate(groupId, userId)) return fail('Bạn không có quyền cấm thành viên này.')
    g.members = g.members.filter((m) => m.userId !== userId)
    g.bans.push({ userId, reason: reason.trim(), at: new Date().toISOString(), by: meId.value })
    audit(g, 'đã cấm', personOf(userId).name, 'ban')
    commit()
    return ok(null)
  }

  function unban(groupId: string, userId: string): ActionResult<null> {
    const g = findGroup(groupId)
    if (!g || !hasPerm(g, meId.value, 'MANAGE_MEMBERS')) return fail('Bạn không có quyền gỡ cấm.')
    g.bans = g.bans.filter((b) => b.userId !== userId)
    audit(g, 'đã gỡ cấm', personOf(userId).name, 'check')
    commit()
    return ok(null)
  }

  /** Tạm khoá chat `minutes` phút; 0 để gỡ. */
  function timeoutMember(groupId: string, userId: string, minutes: number): ActionResult<null> {
    const g = findGroup(groupId)
    const m = g && findMember(g, userId)
    if (!g || !m || !canModerate(groupId, userId)) return fail('Bạn không có quyền tạm khoá thành viên này.')
    m.timeoutUntil = minutes > 0 ? new Date(Date.now() + minutes * 60_000).toISOString() : null
    audit(g, minutes > 0 ? `đã tạm khoá ${minutes} phút` : 'đã gỡ tạm khoá', personOf(userId).name, 'clock')
    commit()
    return ok(null)
  }

  function setNickname(groupId: string, userId: string, nickname: string): ActionResult<null> {
    const g = findGroup(groupId)
    const m = g && findMember(g, userId)
    if (!g || !m) return fail('Không tìm thấy thành viên.')
    if (userId !== meId.value && !canModerate(groupId, userId)) return fail('Bạn không có quyền đổi biệt danh người này.')
    m.nickname = nickname.trim().slice(0, 32) || undefined
    commit()
    return ok(null)
  }

  async function setNicknameFromForm(groupId: string, userId: string, nickname: string): Promise<ActionResult<null>> {
    if (localOnly) return setNickname(groupId, userId, nickname)
    const g = findGroup(groupId)
    const m = g && findMember(g, userId)
    if (!g || !m || !/^[1-9]\d*$/.test(groupId)) return fail('Không tìm thấy thành viên.')
    if (userId !== meId.value && !canModerate(groupId, userId)) return fail('Bạn không có quyền đổi biệt danh người này.')

    const request = version
    try {
      const res = await updateMemberNickname(Number(groupId), userId, nickname)
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      m.nickname = res.nickname ?? undefined
      return ok(null)
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      return fail(apiActionError(e, 'Không cập nhật được biệt danh.'))
    }
  }

  async function timeoutMemberFromForm(groupId: string, userId: string, minutes: number): Promise<ActionResult<null>> {
    if (localOnly) return timeoutMember(groupId, userId, minutes)
    const g = findGroup(groupId)
    const m = g && findMember(g, userId)
    if (!g || !m || !/^[1-9]\d*$/.test(groupId) || !canModerate(groupId, userId)) {
      return fail('Bạn không có quyền tạm khoá thành viên này.')
    }

    const request = version
    try {
      const res = await updateMemberTimeout(Number(groupId), userId, minutes)
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      m.timeoutUntil = res.timeoutUntil
      return ok(null)
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      return fail(apiActionError(e, 'Không cập nhật được trạng thái tạm khoá.'))
    }
  }

  async function kickMemberFromForm(groupId: string, userId: string): Promise<ActionResult<null>> {
    if (localOnly) return kickMember(groupId, userId)
    const g = findGroup(groupId)
    if (!g || !/^[1-9]\d*$/.test(groupId) || !canModerate(groupId, userId)) {
      return fail('Bạn không có quyền mời thành viên này ra khỏi nhóm.')
    }

    const request = version
    try {
      await kickProjectMember(Number(groupId), userId)
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      g.members = g.members.filter((m) => m.userId !== userId)
      return ok(null)
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      return fail(apiActionError(e, 'Không mời được thành viên ra khỏi nhóm.'))
    }
  }

  async function banMemberFromForm(groupId: string, userId: string, reason = ''): Promise<ActionResult<null>> {
    if (localOnly) return banMember(groupId, userId, reason)
    const g = findGroup(groupId)
    if (!g || !/^[1-9]\d*$/.test(groupId) || !canModerate(groupId, userId)) {
      return fail('Bạn không có quyền cấm thành viên này.')
    }

    const request = version
    try {
      const res = await banProjectMember(Number(groupId), userId, reason)
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      if (res.username) registerPeople([{ userId: res.userId, username: res.username }])
      g.members = g.members.filter((m) => m.userId !== userId)
      g.bans = [
        {
          userId: res.userId,
          reason: res.reason ?? '',
          at: res.bannedAt,
          by: res.bannedBy ?? meId.value,
        },
        ...g.bans.filter((b) => b.userId !== res.userId),
      ]
      return ok(null)
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      return fail(apiActionError(e, 'Không cấm được thành viên này.'))
    }
  }

  async function loadGroupBans(groupId: string, signal?: AbortSignal): Promise<ActionResult<Ban[]>> {
    if (localOnly) return ok(findGroup(groupId)?.bans ?? [])
    const g = findGroup(groupId)
    if (!g || !/^[1-9]\d*$/.test(groupId)) return fail('Không tìm thấy nhóm.')
    if (!hasPerm(g, meId.value, 'MANAGE_MEMBERS')) return fail('Bạn không có quyền xem danh sách cấm.')

    const request = version
    try {
      const rows = await getProjectBans(Number(groupId), signal)
      if (signal?.aborted || request !== version || findGroup(groupId) !== g) {
        return fail('Phiên tải đã kết thúc.')
      }
      registerPeople(
        rows.flatMap((b) => [
          ...(b.username ? [{ userId: b.userId, username: b.username }] : []),
          ...(b.bannedBy && b.bannedByUsername ? [{ userId: b.bannedBy, username: b.bannedByUsername }] : []),
        ]),
      )
      g.bans = rows.map((b) => ({
        userId: b.userId,
        reason: b.reason ?? '',
        at: b.bannedAt,
        by: b.bannedBy ?? '',
      }))
      return ok(g.bans)
    } catch (e) {
      if (signal?.aborted || request !== version) return fail('Phiên tải đã kết thúc.')
      return fail(apiActionError(e, 'Không tải được danh sách cấm.'))
    }
  }

  async function unbanFromForm(groupId: string, userId: string): Promise<ActionResult<null>> {
    if (localOnly) return unban(groupId, userId)
    const g = findGroup(groupId)
    if (!g || !/^[1-9]\d*$/.test(groupId) || !hasPerm(g, meId.value, 'MANAGE_MEMBERS')) {
      return fail('Bạn không có quyền gỡ cấm.')
    }

    const request = version
    try {
      await unbanProjectMember(Number(groupId), userId)
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      g.bans = g.bans.filter((b) => b.userId !== userId)
      return ok(null)
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      return fail(apiActionError(e, 'Không gỡ cấm được người dùng này.'))
    }
  }

  /* ----- Lời mời ----- */

  function createInvite(groupId: string, opts: { hours: number | null; maxUses: number | null }): ActionResult<string> {
    const g = findGroup(groupId)
    if (!g) return fail('Không tìm thấy nhóm.')
    if (!hasPerm(g, meId.value, 'MANAGE_MEMBERS')) return fail('Bạn không có quyền tạo lời mời.')
    const prefix = stripDiacritics(g.name).replace(/[^a-z0-9]/g, '').slice(0, 6).toUpperCase() || 'GROUP'
    const code = `${prefix}-${Math.random().toString(36).slice(2, 6).toUpperCase()}`
    g.invites.unshift({
      code,
      createdBy: meId.value,
      createdAt: new Date().toISOString(),
      expiresAt: opts.hours ? new Date(Date.now() + opts.hours * 3_600_000).toISOString() : null,
      maxUses: opts.maxUses,
      uses: 0,
    })
        audit(g, 'đã tạo lời mời', code, 'link')
    commit()
    return ok(code)
  }

  async function createInviteFromForm(
    groupId: string,
    opts: { hours: number | null; maxUses: number | null },
  ): Promise<ActionResult<string>> {
    if (localOnly) return createInvite(groupId, opts)
    if (groupNotice.value) return fail(groupNotice.value)

    const g = findGroup(groupId)
    if (!g) return fail('Không tìm thấy nhóm.')
    if (!hasPerm(g, meId.value, 'MANAGE_MEMBERS')) return fail('Bạn không có quyền tạo mã mời.')

    const projectId = Number(groupId)
    if (!Number.isInteger(projectId) || projectId <= 0) return fail('Mã nhóm không hợp lệ.')

    const request = version

    try {
      const res = await createProjectInvite(projectId, opts)
      if (request !== version) return fail('Tài khoản đã thay đổi.')

      const target = findGroup(groupId)
      if (target && !target.invites.some((i) => i.code === res.code)) {
        target.invites.unshift({
          code: res.code,
          createdBy: meId.value,
          createdAt: res.createdAt ?? new Date().toISOString(),
          expiresAt: res.expiresAt,
          maxUses: res.maxUses,
          uses: 0,
        })
      }
      return ok(res.code)
    } catch (e) {
      console.error(e)
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      if (e instanceof ApiError) {
        if (e.status === 401) return fail('Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại.')
        if (e.status === 403) return fail('Bạn không có quyền tạo mã mời.')
        if (e.status === 404) return fail('Không tìm thấy nhóm.')
        if (e.status === 400) return fail(e.message)
      }
      return fail('Không tạo được mã mời. Hãy thử lại.')
    }
  }

  async function loadGroupInvites(groupId: string, signal?: AbortSignal): Promise<ActionResult<Invite[]>> {
    if (localOnly) return ok(findGroup(groupId)?.invites ?? [])
    const g = findGroup(groupId)
    if (!g || !/^[1-9]\d*$/.test(groupId)) return fail('Không tìm thấy nhóm.')
    if (!hasPerm(g, meId.value, 'MANAGE_MEMBERS')) return fail('Bạn không có quyền xem danh sách mã mời.')

    const request = version
    try {
      const rows = await getProjectInvites(Number(groupId), signal)
      if (signal?.aborted || request !== version || findGroup(groupId) !== g) {
        return fail('Phiên tải đã kết thúc.')
      }
      registerPeople(
        rows
          .filter((r): r is typeof r & { createdBy: string } => !!r.createdBy && !!r.createdByUsername)
          .map((r) => ({ userId: r.createdBy, username: r.createdByUsername })),
      )
      g.invites = rows.map((r) => ({
        code: r.code,
        createdBy: r.createdBy ?? '',
        createdAt: r.createdAt,
        expiresAt: r.expiresAt,
        maxUses: r.maxUses,
        uses: r.uses,
      }))
      return ok(g.invites)
    } catch (e) {
      if (signal?.aborted || request !== version) return fail('Phiên tải đã kết thúc.')
      if (e instanceof ApiError) {
        if (e.status === 401) return fail('Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại.')
        if (e.status === 403) return fail('Bạn không có quyền xem danh sách mã mời.')
        if (e.status === 404) return fail('Không tìm thấy nhóm hoặc bạn không còn trong nhóm.')
      }
      return fail('Không tải được danh sách mã mời. Hãy thử lại.')
    }
  }

  function revokeInvite(groupId: string, code: string): ActionResult<null> {
    const g = findGroup(groupId)
    if (!g || !hasPerm(g, meId.value, 'MANAGE_MEMBERS')) return fail('Bạn không có quyền thu hồi lời mời.')
    g.invites = g.invites.filter((i) => i.code !== code)
    audit(g, 'đã thu hồi lời mời', code, 'x')
    commit()
    return ok(null)
  }

  function isRevokingInvite(groupId: string, code: string): boolean {
    return revokingInvites.value.has(`${groupId}:${code}`)
  }

  async function revokeInviteFromForm(groupId: string, code: string): Promise<ActionResult<null>> {
    if (localOnly) return revokeInvite(groupId, code)
    if (groupNotice.value) return fail(groupNotice.value)

    const g = findGroup(groupId)
    if (!g || !/^[1-9]\d*$/.test(groupId)) return fail('Không tìm thấy nhóm.')
    if (!hasPerm(g, meId.value, 'MANAGE_MEMBERS')) return fail('Bạn không có quyền thu hồi mã mời.')

    const key = `${groupId}:${code}`
    if (revokingInvites.value.has(key)) return fail('Đang thu hồi mã mời.')

    const request = version
    revokingInvites.value.add(key)
    try {
      await revokeProjectInvite(Number(groupId), code)
      if (request !== version || findGroup(groupId) !== g) {
        return fail('Phiên hoặc nhóm đã thay đổi.')
      }
      g.invites = g.invites.filter((i) => i.code !== code)
      return ok(null)
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      if (e instanceof ApiError) {
        if (e.status === 401) return fail('Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại.')
        if (e.status === 403) return fail('Bạn không có quyền thu hồi mã mời.')
        if (e.status === 404) return fail('Không tìm thấy nhóm hoặc mã mời.')
        if (e.status === 400) return fail(e.message)
      }
      return fail('Chưa xác nhận được kết quả thu hồi mã mời. Hãy thử lại.')
    } finally {
      revokingInvites.value.delete(key)
    }
  }

  function updateAutomod(groupId: string, patch: Partial<Group['automod']>): ActionResult<null> {
    const g = findGroup(groupId)
    if (!g || !hasPerm(g, meId.value, 'ADMINISTRATOR')) return fail('Chỉ quản trị viên mới đổi được kiểm duyệt.')
    Object.assign(g.automod, patch)
    commit()
    return ok(null)
  }

  async function updateAutomodFromForm(groupId: string, patch: Partial<Group['automod']>): Promise<ActionResult<null>> {
    if (localOnly) return updateAutomod(groupId, patch)
    const g = findGroup(groupId)
    if (!g || !/^[1-9]\d*$/.test(groupId) || !hasPerm(g, meId.value, 'ADMINISTRATOR')) {
      return fail('Chỉ quản trị viên mới đổi được kiểm duyệt.')
    }

    const next = {
      enabled: patch.enabled ?? g.automod.enabled,
      blockLinks: patch.blockLinks ?? g.automod.blockLinks,
      maxMentions: patch.maxMentions ?? g.automod.maxMentions,
      blockedWords: patch.blockedWords ? [...patch.blockedWords] : [...g.automod.blockedWords],
    }

    const request = version
    try {
      const saved = await updateProjectAutomod(Number(groupId), next)
      if (request !== version || findGroup(groupId) !== g) return fail('Phiên hoặc nhóm đã thay đổi.')
      g.automod = {
        enabled: saved.enabled,
        blockLinks: saved.blockLinks,
        maxMentions: saved.maxMentions,
        blockedWords: [...saved.blockedWords],
      }
      return ok(null)
    } catch (e) {
      if (request !== version) return fail('Tài khoản đã thay đổi.')
      return fail(apiActionError(e, 'Không lưu được cấu hình kiểm duyệt.'))
    }
  }

  async function loadGroupAuditLogs(groupId: string, signal?: AbortSignal): Promise<ActionResult<AuditEntry[]>> {
    if (localOnly) return ok(findGroup(groupId)?.auditLog ?? [])
    const g = findGroup(groupId)
    if (!g || !/^[1-9]\d*$/.test(groupId)) return fail('Không tìm thấy nhóm.')
    if (!hasPerm(g, meId.value, 'ADMINISTRATOR')) return fail('Chỉ quản trị viên mới xem được nhật ký hoạt động.')

    const request = version
    try {
      const rows = await getProjectAuditLogs(Number(groupId), signal)
      if (signal?.aborted || request !== version || findGroup(groupId) !== g) {
        return fail('Phiên tải đã kết thúc.')
      }
      registerPeople(
        rows
          .filter((a): a is typeof a & { actorId: string } => !!a.actorId && !!a.actorUsername)
          .map((a) => ({ userId: a.actorId, username: a.actorUsername })),
      )
      g.auditLog = rows.map((a) => ({
        id: String(a.auditId),
        at: a.createdAt,
        actorId: a.actorId ?? '',
        action: a.action,
        target: a.target,
        icon: (a.icon || 'clipboard') as IconName,
      }))
      return ok(g.auditLog)
    } catch (e) {
      if (signal?.aborted || request !== version) return fail('Phiên tải đã kết thúc.')
      return fail(apiActionError(e, 'Không tải được nhật ký hoạt động.'))
    }
  }

  /* ----- Thoại ----- */

  function joinVoice(groupId: string, channelId: string): ActionResult<null> {
    const g = findGroup(groupId)
    const c = g?.channels.find((x) => x.id === channelId && x.type === 'voice')
    if (!g || !c) return fail('Không tìm thấy kênh thoại.')
    if (!FEATURES.voice) return fail(VOICE_SOON_MESSAGE)
    if (!hasPerm(g, meId.value, 'JOIN_VOICE')) return fail('Bạn không có quyền tham gia kênh thoại.')
    voice.value = { groupId, channelId, muted: false, deafened: false, sharing: false }
    return ok(null)
  }

  function leaveVoice(): void {
    voice.value = null
  }

  function toggleVoice(key: 'muted' | 'deafened' | 'sharing'): void {
    if (!voice.value) return
    voice.value = { ...voice.value, [key]: !voice.value[key] }
    // Tắt nghe thì tự tắt mic
    if (key === 'deafened' && voice.value.deafened) voice.value.muted = true
  }

  function voiceParticipants(groupId: string, channelId: string): string[] {
    if (!FEATURES.voice) return []
    const g = findGroup(groupId)
    const seeded = (VOICE_SEED[channelId] ?? []).filter((id) => g && findMember(g, id))
    return voice.value?.channelId === channelId ? [meId.value, ...seeded] : seeded
  }

  /* ----- Mention ----- */

  /** Tách văn bản thành các đoạn thường/mention để hiển thị. */
  function splitMentions(groupId: string, text: string): { text: string; mention: boolean; me: boolean }[] {
    const g = findGroup(groupId)
    if (!g) return [{ text, mention: false, me: false }]
    const names = new Set<string>(['everyone', 'Trợ lý AI', AI_TAG])
    for (const m of g.members) {
      names.add(personOf(m.userId).name)
      if (m.nickname) names.add(m.nickname)
    }
    for (const r of g.roles) if (!r.isDefault) names.add(r.name)
    const sorted = [...names].sort((a, b) => b.length - a.length).map(escapeRegExp)
    const alternatives = sorted.join('|')
    const splitter = new RegExp(`(@(?:${alternatives}))(?![\\p{L}\\p{N}])`, 'u')
    const exact = new RegExp(`^@(?:${alternatives})$`, 'u')
    const myNames = new Set([`@${personOf(meId.value).name}`, `@${displayName(groupId, meId.value)}`, '@everyone'])
    for (const r of memberRoles(groupId, meId.value)) myNames.add(`@${r.name}`)
    // split với nhóm bắt giữ: các phần tử lẻ là mention
    return text
      .split(splitter)
      .map((part, i) => ({ text: part, mention: i % 2 === 1 && exact.test(part), me: i % 2 === 1 && myNames.has(part) }))
      .filter((part) => part.text)
  }

  return {
    meId,
    groupNotice,
    groups,
    messages,
    voice,
    typing,
    totalUnread,
    person: personOf,
    group,
    can,
    visibleChannels,
    canSeeChannel,
    member,
    memberRoles,
    displayName,
    nameColor,
    isTimedOutIn,
    channelMessages,
    loadChannelMessages,
    searchChannelMessagesFromForm,
    threadReplies,
    findMessage,
    pinnedMessages,
    mentionsMe,
    unreadCount,
    groupUnread,
    markRead,
    markReadFromServer,
    markGroupRead,
    markGroupReadFromServer,
    toggleGroupMuteFromForm,
    notifyTyping,
    createGroup,
    createFromForm,
    refreshGroup,
    updateGroup,
    canEditGroupInfo,
    saveGroupInfo,
    saveGroupAvatar,
    deleteGroup,
    deleteFromForm,
    isDeleting,
    leaveGroup,
    leaveFromForm,
    isLeaving,
    joinByCode,
    joinFromForm,
    previewInviteLink,
    acceptInviteLink,
    loadPublicGroups,
    joinPublicFromForm,
    createChannel,
    createChannelFromForm,
    updateChannel,
    updateChannelFromForm,
    deleteChannel,
    deleteChannelFromForm,
    createCategory,
    createCategoryFromForm,
    canPost,
    sendFromComposer,
    sendMessage,
    sendTextMessage,
    editMessage,
    editMessageFromForm,
    deleteMessage,
    deleteMessageFromForm,
    canModerateMessage,
    togglePin,
    togglePinFromForm,
    toggleReaction,
    toggleReactionFromForm,
    fetchAttachmentBlob,
    downloadAttachment,
    createPlanTasks,
    askAIAboutMessage,
    /** Kênh này gọi được Trợ lý AI không (để gợi ý tag @AI TaskFlow). */
    canUseAI: (groupId: string, channelId: string): boolean => {
      const g = state.value.groups.find((x) => x.id === groupId)
      const c = g?.channels.find((x) => x.id === channelId)
      return !!g && !!c && aiAllowed(g, c)
    },
    canAskAI: (message: Message): boolean => {
      if (message.system || message.authorId === AI_BOT_ID) return false
      const g = state.value.groups.find((x) => x.channels.some((c) => c.id === message.channelId))
      const c = g?.channels.find((x) => x.id === message.channelId)
      return !!g && !!c && aiAllowed(g, c)
    },
    postEventCard,
    postTaskCard,
    canManageRole,
    createRole,
    createRoleFromForm,
    updateRole,
    updateRoleFromForm,
    deleteRole,
    deleteRoleFromForm,
    moveRole,
    moveRoleFromForm,
    toggleMemberRole,
    toggleMemberRoleFromForm,
    canModerate,
    addMembers,
    addMembersFromForm,
    registerPeople,
    kickMember,
    kickMemberFromForm,
    banMember,
    banMemberFromForm,
    unban,
    unbanFromForm,
    loadGroupBans,
    timeoutMember,
    timeoutMemberFromForm,
    setNickname,
    setNicknameFromForm,
    createInvite,
    createInviteFromForm,
    loadGroupInvites,
    revokeInvite,
    revokeInviteFromForm,
    isRevokingInvite,
    updateAutomod,
    updateAutomodFromForm,
    loadGroupAuditLogs,
    joinVoice,
    leaveVoice,
    toggleVoice,
    voiceParticipants,
    splitMentions,
  }
}

/** Chỉ dùng cho kiểm thử: nạp lại dữ liệu mẫu và chỉnh độ trễ của AI. */
export function __resetGroups(options: { aiDelay?: number; aiResponder?: GroupAiResponder | null } = {}): void {
  loadedFor = null
  if (options.aiDelay !== undefined) aiDelay = options.aiDelay
  // Test mặc định dùng câu trả lời mẫu (không gọi mạng); muốn thử luồng AI thì truyền responder giả
  aiResponder = options.aiResponder ?? null
  try {
    localStorage.removeItem(storageKey(meId.value))
  } catch {
    /* bỏ qua */
  }
  load(meId.value,true)
}
