/**
 * Trợ lý AI trong kênh chat nhóm (phần của tính năng AI, tách khỏi useGroups.ts).
 *
 * useGroups.ts chỉ cần vài dòng nối vào: tạo `createGroupAi(host)` rồi gọi `reply`, `onSent`,
 * `authorOf`, `loadBot` và trả `api` ra ngoài. Mọi thứ còn lại (gọi AI thật, bot AI TaskFlow lưu câu trả
 * lời vào kênh, hỏi AI về một tin nhắn) nằm ở đây.
 */
import type { Ref } from 'vue'
import type { ChannelMessageDto } from '@/services/ProjectService'
import { useWorkspace } from '../composables/useWorkspace'
import { projects } from '../tasks/taskStore'
import { AI_BOT_ID } from './data'
import {
  askGroupAi,
  CONTEXT_MESSAGES,
  describeGroupAiError,
  detectMode,
  getAiBot,
  tasksContext,
  type GroupAiProgress,
  type GroupAiReply,
  type GroupAiRequest,
  type GroupAiResponder,
} from './groupAiService'
import type { Channel, Group, GroupMember, Message, MessageEmbed, Permission, Person } from './types'
import { normalizeText } from '@/shared/utils/text'
import { factAnswer } from '../assistant/assistantFacts'
import { shortDate } from '../tasks/taskFormat'
import { draftText } from '../assistant/aiProgress'

/** Gọi bot: @Trợ lý nhóm; các tên cũ @AI TaskFlow, @Trợ lý AI, @AI vẫn dùng được (tên dài đứng trước để bỏ trọn cả tag). */
export const AI_MENTION = /@(trợ lý nhóm|ai taskflow|trợ lý ai|ai)(?![\p{L}\p{N}])/iu
/** Tag gợi ý trong khung soạn tin để gọi Trợ lý AI */
export const AI_TAG = 'Trợ lý nhóm'
/** Tên bot trong đoạn hội thoại gửi cho máy chủ: phải trùng GroupAssistant.BotName ở backend */
export const AI_AUTHOR = 'AI TaskFlow'

/** Hiện dưới ô nhập khi sắp hỏi AI: AI chạy qua API của Google, không nằm trên máy chủ của nhóm */
export const AI_NOTICE = 'Câu hỏi, tin gần đây và công việc của nhóm sẽ được gửi cho AI của Google. Đừng hỏi AI khi kênh có thông tin riêng tư.'

type Result<T> = { ok: true; value: T } | { ok: false; error: string }

/** Những gì của useGroups.ts mà phần AI cần dùng (truyền hàm để không phải sửa code của nhóm). */
export interface GroupAiHost {
  state: Ref<{ groups: Group[]; messages: Message[] }>
  typing: Ref<Record<string, string[]>>
  /** Ai đang dùng (đổi tài khoản thì bỏ câu trả lời đang chờ) */
  owner: () => string | null
  /** Nhóm cục bộ (Khách/demo): không có máy chủ, không có bot */
  isLocal: () => boolean
  me: () => string
  commit: () => void
  newMessage: (channelId: string, authorId: string, text: string, extra?: Partial<Message>) => Message
  /** Thêm/thay tin theo id (tin của bot có thể đến trước qua SignalR) */
  upsert: (m: Message) => void
  /** Đổi tin từ máy chủ sang Message (giống tin nhận qua API) */
  fromRow: (row: ChannelMessageDto) => Message
  findGroup: (id: string) => Group | undefined
  findMember: (group: Group, userId: string) => GroupMember | undefined
  hasPerm: (group: Group, userId: string, perm: Permission) => boolean
  personOf: (id: string) => Person
  isAIChannel: (channel: Channel) => boolean
  /** Câu trả lời mẫu tại chỗ của nhóm (không cần AI) */
  localReply: (group: Group, channel: Channel, text: string) => { text: string; embed: MessageEmbed | null }
  /** Cách trả lời mẫu có độ trễ của nhóm (dùng khi không gọi AI thật, vd. trong test) */
  localSchedule: (group: Group, channel: Channel, text: string, threadParentId: string | null) => void
}

const numericId = (id: string | null | undefined): number | undefined =>
  id && /^\d+$/.test(id) ? Number(id) : undefined

export function createGroupAi(host: GroupAiHost) {
  /** Gọi AI thật (backend). null = chỉ dùng câu trả lời mẫu tại chỗ (dùng trong test). */
  let responder: GroupAiResponder | null = askGroupAi
  /** User_Id của bot AI TaskFlow trên máy chủ: tin của nó hiển thị như tin của Trợ lý AI. */
  let botUserId: string | null = null

  const messages = () => host.state.value.messages

  function setTyping(channelId: string, on: boolean): void {
    const others = (host.typing.value[channelId] ?? []).filter((id) => id !== AI_BOT_ID)
    host.typing.value = { ...host.typing.value, [channelId]: on ? [...others, AI_BOT_ID] : others }
  }

  /**
   * Tin nháp "Trợ lý AI đang viết…" ngay trong kênh, chỉ người hỏi thấy (không lưu): hiện bước AI đang làm,
   * số giây và chữ AI đang viết dần. Xong thì gỡ, câu trả lời thật (đã soát) thay vào.
   */
  function startDraft(channelId: string, extra: Partial<Message>): { progress?: (p: GroupAiProgress) => void; stop: () => void } {
    if (host.isLocal()) return { stop: () => {} }
    const draft = host.newMessage(channelId, AI_BOT_ID, '', { ...extra, onlyMe: true, aiDraft: { stage: 'reading', since: Date.now() } })
    messages().push(draft)
    const live = () => messages().find((m) => m.id === draft.id)
    return {
      progress: (p) => {
        const m = live()
        if (!m?.aiDraft) return
        m.aiDraft = { ...m.aiDraft, stage: p.stage }
        if (p.stage === 'retrying') m.text = ''
        else if (p.text != null) m.text = draftText(p.text)
      },
      stop: () => {
        const i = messages().findIndex((m) => m.id === draft.id)
        if (i >= 0) messages().splice(i, 1)
      },
    }
  }

  /** Nhóm/kênh trên máy chủ có id dạng số; gửi kèm để backend lưu câu trả lời dưới tên bot. */
  function serverIds(group: Group, channel: Channel) {
    if (host.isLocal()) return {}
    const projectId = numericId(group.id)
    const channelId = numericId(channel.id)
    return projectId && channelId ? { projectId, channelId } : {}
  }

  /** Tin của bot: lấy từ máy chủ nếu đã lưu (cả nhóm thấy), không thì tin tạm chỉ người hỏi thấy. */
  function postReply(channelId: string, r: Pick<GroupAiReply, 'saved'>, text: string, extra: Partial<Message>): void {
    if (r.saved) {
      botUserId = r.saved.authorId
      host.upsert(host.fromRow(r.saved))
    } else {
      const m = host.newMessage(channelId, AI_BOT_ID, text, { ...extra, onlyMe: !host.isLocal() })
      if (!messages().some((x) => x.id === m.id)) messages().push(m)
    }
    host.commit()
  }

  /** Chủ đề kế hoạch: phần sau "kế hoạch (cho|về)", không có thì lấy tên nhóm. */
  function planTopic(group: Group, text: string): string {
    const raw = text.replace(AI_MENTION, '').trim()
    const match = raw.match(/kế\s*hoạch\s*(cho|về)?\s*(.+)/iu)
    return (match?.[2] ?? group.name).replace(/[.?!]+$/, '').trim() || group.name
  }

  /** Tin của Trợ lý AI mà tin này đang trả lời (Reply), nếu có. */
  function repliedBotMessage(sent: Message | undefined): Message | undefined {
    if (!sent?.replyToId) return undefined
    return messages().find((m) => m.id === sent.replyToId && m.authorId === AI_BOT_ID && !m.system)
  }

  /**
   * Dữ liệu gửi cho AI: tin gần nhất trong kênh (bỏ tin hệ thống, tin của bot và các câu gọi bot).
   * Khi người dùng trả lời một tin của AI, câu trả lời trước đó của AI được thêm vào cuối để AI nói tiếp.
   */
  function buildRequest(group: Group, channel: Channel, text: string, threadParentId: string | null, sent?: Message): GroupAiRequest {
    const mode = detectMode(normalizeText(text))
    const previous = repliedBotMessage(sent)
    const lines = messages()
      .filter((m) => m.channelId === channel.id && !m.system && m.authorId !== AI_BOT_ID && m.id !== sent?.id && m.text.trim() && !AI_MENTION.test(m.text))
      .slice(-CONTEXT_MESSAGES)
      .map((m) => ({ author: host.personOf(m.authorId).name, text: m.text, at: m.at }))
    if (previous) lines.push({ author: AI_AUTHOR, text: previous.text, at: previous.at })

    const ids = serverIds(group, channel)
    let tasks: string | undefined
    // Nhóm trên máy chủ: máy chủ tự đọc việc từ DB (và tự trả lời câu dữ kiện), không cần gửi
    if (mode === 'ask' && !ids.channelId) {
      const project = projects.find((p) => p.groupId === group.id)
      if (project) {
        const { tasks: all } = useWorkspace()
        tasks = tasksContext(
          all.value.filter((t) => t.projectId === project.id),
          (id) => host.personOf(id).name,
        )
      }
    }

    return {
      mode,
      question: text.replace(AI_MENTION, '').trim() || text.trim(),
      topic: mode === 'plan' ? planTopic(group, text) : undefined,
      channelName: channel.name,
      messages: lines,
      tasks,
      ...ids,
      ...(ids.channelId && numericId(threadParentId) ? { threadParentId: numericId(threadParentId) } : {}),
      // Trả lời lại vào tin người dùng vừa gửi khi họ đang trả lời AI
      ...(ids.channelId && previous && numericId(sent?.id) ? { replyToId: numericId(sent?.id) } : {}),
      // Để bot hỏi lại khi câu hỏi chưa rõ rồi ghép các câu bổ sung (máy chủ đọc cả chuỗi từ DB)
      ...(ids.channelId && mode === 'ask' && numericId(sent?.id) ? { askedId: numericId(sent?.id) } : {}),
    }
  }

  /**
   * Câu hỏi dữ kiện về việc của nhóm CỤC BỘ (hạn, ai làm, đếm, danh sách): tính bằng code từ dữ liệu trên máy,
   * vì model 4B hay đếm/lọc sai và bịa người. null = câu cần AI. Nhóm trên máy chủ thì máy chủ tự tính từ DB
   * (Services/GroupFacts.cs) để bot chỉ đăng điều máy chủ kiểm được.
   */
  function groupFact(group: Group, text: string): string | null {
    const project = projects.find((p) => p.groupId === group.id)
    if (!project) return null
    const { tasks: all } = useWorkspace()
    const tasks = all.value.filter((t) => t.projectId === project.id)
    const nameOf = (id: string) => host.personOf(id).name
    const people = group.members.filter((m) => m.userId !== AI_BOT_ID).map((m) => ({ id: m.userId, name: nameOf(m.userId) }))
    const fact = factAnswer({
      question: text.replace(AI_MENTION, '').trim(), tasks, projects: [project], me: host.me(), nameOf, people,
    })
    if (!fact) return null
    const lines = fact.tasks.map((t) => {
      const task = tasks.find((x) => x.id === t.id)
      const who = task?.assigneeId ? ` – ${nameOf(task.assigneeId)}` : ''
      return `- ${t.code} ${t.title} (hạn ${task ? shortDate(task.due) : t.due})${who}`
    })
    // "bạn" trong câu trả lời là người hỏi: ghi rõ tên vì cả nhóm cùng đọc
    const head = fact.text.replace(/\bcủa bạn\b/g, `của ${nameOf(host.me())}`)
    return [head, ...lines].join('\n')
  }

  /** Được gọi Trợ lý AI trong kênh này không (kênh bật AI và có quyền dùng AI). */
  function allowed(group: Group, channel: Channel): boolean {
    if (channel.type !== 'text' || !channel.aiAccess || !host.hasPerm(group, host.me(), 'USE_AI')) return false
    // Nhóm cục bộ (Khách/demo) cần bot là thành viên; nhóm trên máy chủ dùng tài khoản bot AI TaskFlow
    return !host.isLocal() || !!host.findMember(group, AI_BOT_ID)
  }

  /**
   * Trả lời một câu gọi bot: gọi AI thật, lỗi thì báo lý do (tóm tắt/kế hoạch kèm bản mẫu tại chỗ).
   * `sent` là tin vừa gửi: nếu nó trả lời một tin của AI thì AI trả lời lại vào đúng tin đó.
   */
  function reply(group: Group, channel: Channel, text: string, threadParentId: string | null, sent?: Message): void {
    const channelId = channel.id
    const replyToId = repliedBotMessage(sent) ? sent!.id : null
    // Nhóm cục bộ, hỏi dữ kiện (không phải đang nói tiếp với AI): trả lời bằng code tại chỗ
    const local = !serverIds(group, channel).channelId
    const fact = local && detectMode(normalizeText(text)) === 'ask' && !replyToId ? groupFact(group, text) : null
    if (fact) return postReply(channelId, { saved: null }, fact, { threadParentId, replyToId: null })
    if (!responder) return host.localSchedule(group, channel, text, threadParentId)

    const ownerKey = host.owner()
    const req = buildRequest(group, channel, text, threadParentId, sent)
    setTyping(channelId, true)
    const draft = startDraft(channelId, { threadParentId, replyToId: replyToId ?? (req.askedId ? sent?.id ?? null : null) })
    responder(req, draft.progress)
      .then((r) => ({
        text: r.text,
        saved: r.saved,
        embed: r.plan ? ({ type: 'plan', title: `Kế hoạch: ${req.topic}`, items: r.plan } as MessageEmbed) : null,
      }))
      .catch((e: unknown) => {
        const why = describeGroupAiError(e)
        if (req.mode === 'ask') return { text: why, embed: null, saved: null }
        // Tóm tắt / kế hoạch vẫn có bản đơn giản dùng được
        const local = host.localReply(group, channel, text)
        return { text: `${why} Tạm trả lời bằng mẫu có sẵn:\n${local.text}`, embed: local.embed, saved: null }
      })
      .then((r) => {
        draft.stop()
        setTyping(channelId, false)
        // Người dùng đã đăng xuất/đổi tài khoản hoặc nhóm đã bị xoá thì bỏ câu trả lời
        if (ownerKey !== host.owner() || !host.findGroup(group.id)) return
        postReply(channelId, r, r.text, { embed: r.embed, threadParentId, replyToId })
      })
  }

  /** Tin này có gọi bot không: @AI TaskFlow, nhắn trong kênh AI, hoặc trả lời (Reply) một tin của AI. */
  function wantsReply(channel: Channel, text: string, sent: Message): boolean {
    return AI_MENTION.test(text) || host.isAIChannel(channel) || !!repliedBotMessage(sent)
  }

  /** Sau khi gửi tin lên máy chủ: tin gọi bot thì bot trả lời. */
  function onSent(group: Group, channel: Channel, text: string, sent: Message): void {
    if (allowed(group, channel) && wantsReply(channel, text, sent)) {
      reply(group, channel, text, sent.threadParentId ?? null, sent)
    }
  }

  /**
   * Hỏi AI về một tin nhắn, giống "Hỏi Meta AI": AI đọc tin đó cùng các tin trước nó rồi trả lời
   * ngay dưới tin (trả lời vào tin đó), kèm câu hỏi riêng nếu có. Nhóm trên máy chủ: bot lưu câu trả lời
   * vào kênh cho cả nhóm thấy; nhóm cục bộ: chỉ người hỏi thấy.
   */
  function askAIAboutMessage(messageId: string, question = ''): Result<true> {
    const fail = (error: string): Result<true> => ({ ok: false, error })
    const target = messages().find((m) => m.id === messageId)
    if (!target || target.system || target.authorId === AI_BOT_ID) return fail('Không phân tích được tin nhắn này.')
    const group = host.state.value.groups.find((g) => g.channels.some((c) => c.id === target.channelId))
    const channel = group?.channels.find((c) => c.id === target.channelId)
    if (!group || !channel) return fail('Không tìm thấy kênh của tin nhắn.')
    if (!allowed(group, channel)) return fail('Kênh này chưa bật Trợ lý nhóm hoặc bạn chưa có quyền dùng AI.')
    if ((host.typing.value[channel.id] ?? []).includes(AI_BOT_ID)) return fail('Trợ lý nhóm đang trả lời, chờ chút nhé.')

    const channelId = channel.id
    const ownerKey = host.owner()
    const inChannel = messages().filter((m) => m.channelId === channelId && !m.system && m.authorId !== AI_BOT_ID && m.text.trim())
    const before = inChannel.slice(0, Math.max(0, inChannel.indexOf(target))).slice(-15)
    const line = (m: Message) => ({ author: host.personOf(m.authorId).name, text: m.text, at: m.at })
    const ids = serverIds(group, channel)
    const req: GroupAiRequest = {
      mode: 'message',
      question: question.trim(),
      target: line(target),
      channelName: channel.name,
      messages: before.map(line),
      ...ids,
      ...(ids.channelId && numericId(target.id) ? { replyToId: numericId(target.id) } : {}),
      ...(ids.channelId && numericId(target.threadParentId) ? { threadParentId: numericId(target.threadParentId) } : {}),
    }

    setTyping(channelId, true)
    const draft = startDraft(channelId, { replyToId: messageId, threadParentId: target.threadParentId ?? null })
    const answer: Promise<GroupAiReply> = responder ? responder(req, draft.progress) : Promise.reject(new Error('User chưa đăng nhập'))
    answer
      .catch((e: unknown): GroupAiReply => ({ text: describeGroupAiError(e), plan: null, saved: null }))
      .then((r) => {
        draft.stop()
        setTyping(channelId, false)
        if (ownerKey !== host.owner() || !messages().some((m) => m.id === messageId)) return
        postReply(channelId, r, r.text, { replyToId: messageId, threadParentId: target.threadParentId ?? null })
      })
    return { ok: true, value: true }
  }

  function inChannelOf(message: Message): { g?: Group; c?: Channel } {
    const g = host.state.value.groups.find((x) => x.channels.some((c) => c.id === message.channelId))
    return { g, c: g?.channels.find((x) => x.id === message.channelId) }
  }

  return {
    reply,
    onSent,
    /** Tin vừa gửi có trả lời một tin của Trợ lý AI không (để AI tự trả lời lại) */
    repliesToBot: (sent: Message): boolean => !!repliedBotMessage(sent),
    /** Tin của tài khoản bot trên máy chủ hiển thị như tin của Trợ lý AI */
    authorOf: (userId: string): string => (botUserId && userId === botUserId ? AI_BOT_ID : userId),
    /** Hỏi máy chủ id của bot rồi đổi các tin đã tải của bot sang Trợ lý AI */
    loadBot(): void {
      getAiBot()
        .then((id) => {
          botUserId = id
          if (id) for (const m of messages()) if (m.authorId === id) m.authorId = AI_BOT_ID
        })
        .catch(() => {})
    },
    /** Chỉ dùng cho kiểm thử: null = câu trả lời mẫu tại chỗ, không gọi mạng */
    setResponder(r: GroupAiResponder | null): void {
      responder = r
    },
    /** Các hàm useGroups() trả ra cho giao diện */
    api: {
      askAIAboutMessage,
      /** Kênh này gọi được Trợ lý AI không (để gợi ý tag @AI TaskFlow). */
      canUseAI(groupId: string, channelId: string): boolean {
        const g = host.findGroup(groupId)
        const c = g?.channels.find((x) => x.id === channelId)
        return !!g && !!c && allowed(g, c)
      },
      canAskAI(message: Message): boolean {
        if (message.system || message.authorId === AI_BOT_ID) return false
        const { g, c } = inChannelOf(message)
        return !!g && !!c && allowed(g, c)
      },
    },
  }
}
