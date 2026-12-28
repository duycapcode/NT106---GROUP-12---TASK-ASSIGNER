<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import AppIcon from '@/shared/components/AppIcon.vue'
import { loadJSON, saveJSON } from '../composables/storage'
import { useTasks } from '../tasks/taskStore'
import { QUICK_LABELS, segment, type QuickKind } from './assistantBrain'
import { useAssistant } from './useAssistant'
import robotUrl from './robot.webp'
import AiProgressLine from './AiProgressLine.vue'
import AssistantActionCard from './AssistantActionCard.vue'
import { progressLabel } from './aiProgress'

/* =============================================================
 * Robot trợ lý nổi trên khu làm việc: kéo đi đâu cũng được (thả ra tự dạt vào mép
 * gần nhất, nhớ vị trí), bấm để mở ô chat. Trả lời câu hỏi; làm việc, nhóm, kênh, lịch khi được nhờ, sau khi người dùng xác nhận.
 * ============================================================= */

/** Cỡ robot (px). CSS dùng chung số này qua v-bind, chỉ cần sửa ở đây. */
const SIZE = 83
const sizePx = `${SIZE}px`
const MARGIN = 16
const TOPBAR = 72
/** Ngăn chi tiết công việc rộng min(38.75rem, 100vw) */
const DRAWER_W = 620
const PANEL_W = 380

const route = useRoute()
const router = useRouter()
const store = useTasks()
const assistant = useAssistant()
const { messages, busy, open } = assistant

/* ---------- Vị trí robot ---------- */

type Side = 'left' | 'right'
interface SavedPos {
  side: Side
  /** null = mặc định sát đáy */
  y: number | null
}
const POS_KEY = 'taskflow:assistant:pos'
const DEFAULT_POS: SavedPos = { side: 'right', y: null }

const pos = ref<SavedPos>(loadJSON(POS_KEY, DEFAULT_POS))
const vw = ref(window.innerWidth)
const vh = ref(window.innerHeight)
const onResize = () => {
  vw.value = window.innerWidth
  vh.value = window.innerHeight
}

const drawerOpen = computed(() => route.name === 'tasks' && !!route.query.task)
/** Trang chat nhóm có ô soạn tin ở đáy: nâng robot lên để không che nút gửi. */
const lift = computed(() => (String(route.name ?? '').startsWith('team') ? 76 : 0))
/** Màn hẹp mà ngăn chi tiết đang mở (chiếm gần hết bề ngang): ẩn robot để không che ô bình luận. */
const hidden = computed(() => drawerOpen.value && pos.value.side === 'right' && vw.value < DRAWER_W + SIZE * 3)

const minY = TOPBAR + 8
const maxY = computed(() => Math.max(minY, vh.value - SIZE - MARGIN - lift.value))
const clampY = (y: number) => Math.min(maxY.value, Math.max(minY, y))

const restX = computed(() => {
  if (pos.value.side === 'left') return MARGIN
  const avoid = drawerOpen.value ? Math.min(DRAWER_W, vw.value) : 0
  return vw.value - SIZE - MARGIN - avoid
})
const restY = computed(() => clampY(pos.value.y ?? Number.POSITIVE_INFINITY))

// Đang kéo
const drag = ref<{ x: number; y: number } | null>(null)
let start: { px: number; py: number; x: number; y: number; id: number } | null = null
let suppressClick = false

const botX = computed(() => drag.value?.x ?? restX.value)
const botY = computed(() => drag.value?.y ?? restY.value)

// Nghe di chuyển trên cả cửa sổ: chuột lướt nhanh ra khỏi robot vẫn kéo được
function onPointerDown(e: PointerEvent) {
  if (e.button !== 0) return
  // Chặn kéo-thả ảnh mặc định của trình duyệt (nó huỷ luồng pointer giữa chừng) và bôi đen chữ
  if (e.pointerType === 'mouse') e.preventDefault()
  start = { px: e.clientX, py: e.clientY, x: botX.value, y: botY.value, id: e.pointerId }
  window.addEventListener('pointermove', onPointerMove)
  window.addEventListener('pointerup', onPointerUp)
  window.addEventListener('pointercancel', onPointerUp)
}

function stopListening() {
  window.removeEventListener('pointermove', onPointerMove)
  window.removeEventListener('pointerup', onPointerUp)
  window.removeEventListener('pointercancel', onPointerUp)
}

function onPointerMove(e: PointerEvent) {
  if (!start || e.pointerId !== start.id) return
  const dx = e.clientX - start.px
  const dy = e.clientY - start.py
  if (!drag.value && Math.hypot(dx, dy) < 5) return
  drag.value = {
    x: Math.min(vw.value - SIZE - 4, Math.max(4, start.x + dx)),
    y: Math.min(vh.value - SIZE - 4, Math.max(4, start.y + dy)),
  }
}

function onPointerUp(e: PointerEvent) {
  if (!start || e.pointerId !== start.id) return
  start = null
  stopListening()
  if (!drag.value) return
  // Thả ra: dạt vào mép trái/phải gần nhất, giữ độ cao
  const center = drag.value.x + SIZE / 2
  const side: Side = center < vw.value / 2 ? 'left' : 'right'
  const y = clampY(drag.value.y)
  pos.value = { side, y: y >= maxY.value - 1 ? null : y }
  saveJSON(POS_KEY, pos.value)
  drag.value = null
  // Cú "click" trình duyệt sinh ra ngay sau khi thả không được tính là bấm mở chat.
  // Tự xoá cờ ở lượt sau, vì thả ra ngoài robot thì robot không nhận click nào.
  suppressClick = true
  setTimeout(() => (suppressClick = false), 0)
}

function onClick() {
  if (suppressClick) {
    suppressClick = false
    return
  }
  toggle()
}

function resetPosition() {
  pos.value = { ...DEFAULT_POS }
  saveJSON(POS_KEY, pos.value)
}

/* ---------- Ô chat ---------- */

const mobile = computed(() => vw.value < 640)
const panelStyle = computed(() => {
  if (mobile.value) return {}
  const gap = 12
  const x = botX.value
  const y = botY.value
  const clampLeft = (l: number) => Math.min(vw.value - PANEL_W - MARGIN, Math.max(MARGIN, l))
  const roomAbove = y - gap - TOPBAR - 8
  const roomBelow = vh.value - (y + SIZE + gap) - MARGIN

  // Đủ chỗ trên/dưới robot thì mở ở đó (thẳng hàng mép robot); không thì mở bên cạnh robot.
  if (Math.max(roomAbove, roomBelow) >= 420) {
    const above = roomAbove >= roomBelow
    const height = Math.min(560, above ? roomAbove : roomBelow)
    const left = clampLeft(pos.value.side === 'right' ? x + SIZE - PANEL_W : x)
    const top = above ? y - gap - height : y + SIZE + gap
    return { left: `${left}px`, top: `${top}px`, height: `${height}px` }
  }
  const height = Math.min(560, vh.value - TOPBAR - 8 - MARGIN)
  const left = clampLeft(pos.value.side === 'right' ? x - gap - PANEL_W : x + SIZE + gap)
  const top = Math.min(vh.value - MARGIN - height, Math.max(TOPBAR + 8, y + SIZE - height))
  return { left: `${left}px`, top: `${top}px`, height: `${height}px` }
})

const input = ref('')
const inputEl = ref<HTMLTextAreaElement | null>(null)
const botEl = ref<HTMLButtonElement | null>(null)
const listEl = ref<HTMLElement | null>(null)

function toggle() {
  open.value ? close() : show()
}

function show() {
  assistant.ensureGreeting()
  open.value = true
  nextTick(() => {
    scrollToEnd()
    if (!mobile.value) inputEl.value?.focus()
  })
}

function close() {
  open.value = false
  nextTick(() => botEl.value?.focus())
}

function scrollToEnd() {
  const el = listEl.value
  if (el) el.scrollTop = el.scrollHeight
}

// Câu trả lời đang hiện dần: luôn cuộn xuống cuối
watch(
  () => messages.value.map((m) => m.text.length).join(),
  () => nextTick(scrollToEnd),
)

function send() {
  const q = input.value.trim()
  if (!q || busy.value) return
  input.value = ''
  void assistant.askAi(q)
}

function onKeydown(e: KeyboardEvent) {
  if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) {
    e.preventDefault()
    send()
  }
}

// Hai câu hay hỏi nhất do code trả lời ngay (dữ liệu đã xếp sẵn); AI để cho câu hỏi tự do
const QUICK: QuickKind[] = ['first', 'today', 'risk', 'overdue', 'soon', 'progress']
const AI_SUGGESTIONS = ['Lên kế hoạch tuần này giúp tôi']
/** Gợi ý câu lệnh: điền vào ô gõ (chưa gửi) để người dùng sửa tên việc cho đúng */
const COMMAND_HINT = 'tạo việc '

function hintCommand() {
  input.value = COMMAND_HINT
  nextTick(() => inputEl.value?.focus())
}

function quick(kind: QuickKind) {
  assistant.askQuick(kind)
}

function suggest(q: string) {
  if (busy.value) return
  void assistant.askAi(q)
}

const exists = (code: string) => store.taskByCode(code)?.title ?? false
function openTask(code: string) {
  void router.push({ name: 'tasks', query: { task: code } })
  if (mobile.value) close()
}

function openGroup(to: { groupId: string; channelId?: string }) {
  void router.push({ name: 'team-channel', params: { groupId: to.groupId, channelId: to.channelId } })
  if (mobile.value) close()
}

const myOverdue = computed(() => assistant.greeting().myOverdue)
const statusText = computed(() => {
  if (!busy.value) return 'AI Gemini · đừng gửi thông tin riêng tư'
  const stage = messages.value[messages.value.length - 1]?.stage
  return stage ? progressLabel(stage) : 'Đang trả lời…'
})

function onGlobalKey(e: KeyboardEvent) {
  if (e.key === 'Escape' && open.value) close()
}

onMounted(() => {
  window.addEventListener('resize', onResize)
  window.addEventListener('keydown', onGlobalKey)
})
onBeforeUnmount(() => {
  window.removeEventListener('resize', onResize)
  window.removeEventListener('keydown', onGlobalKey)
  stopListening()
})
</script>

<template>
  <button
    v-show="!hidden"
    ref="botEl"
    type="button"
    class="asst-bot"
    :class="{ 'is-dragging': drag, 'is-open': open }"
    :style="{ transform: `translate(${botX}px, ${botY}px)` }"
    :aria-label="open ? 'Đóng trợ lý TaskFlow' : 'Mở trợ lý TaskFlow'"
    :aria-expanded="open"
    aria-controls="asst-panel"
    title="Trợ lý cá nhân · kéo để di chuyển, nhấn đúp để về góc"
    data-test="assistant-bot"
    @pointerdown="onPointerDown"
    @dragstart.prevent
    @click="onClick"
    @dblclick="resetPosition"
  >
    <img :src="robotUrl" alt="" draggable="false" class="asst-bot__img" />
    <span v-if="myOverdue && !open" class="asst-bot__badge" data-test="assistant-badge">
      {{ myOverdue > 9 ? '9+' : myOverdue }}
      <span class="sr-only">việc của bạn đã quá hạn</span>
    </span>
  </button>

  <Transition name="asst-pop">
    <section
      v-if="open"
      id="asst-panel"
      class="asst-panel"
      :class="{ 'is-mobile': mobile }"
      :style="panelStyle"
      role="dialog"
      aria-label="Trợ lý cá nhân"
      data-test="assistant-panel"
    >
      <header class="asst-panel__head">
        <img :src="robotUrl" alt="" class="asst-panel__avatar" />
        <div class="asst-panel__title">
          <strong>Trợ lý cá nhân</strong>
          <span :class="{ 'is-busy': busy }">{{ statusText }}</span>
        </div>
        <button type="button" class="asst-icon" title="Xoá cuộc trò chuyện" aria-label="Xoá cuộc trò chuyện" data-test="assistant-clear" @click="assistant.clear()">
          <AppIcon name="trash" :size="17" />
        </button>
        <button type="button" class="asst-icon" title="Đưa robot về góc phải" aria-label="Đưa robot về góc phải" @click="resetPosition">
          <AppIcon name="rotate" :size="17" />
        </button>
        <button type="button" class="asst-icon" title="Đóng (Esc)" aria-label="Đóng trợ lý" data-test="assistant-close" @click="close">
          <AppIcon name="x" :size="18" />
        </button>
      </header>

      <div ref="listEl" class="asst-panel__list" aria-live="polite">
        <div
          v-for="m in messages"
          :key="m.id"
          class="asst-msg"
          :class="[`asst-msg--${m.role}`, { 'is-error': m.kind === 'error', 'is-checking': m.checking && !!m.text }]"
          :data-test="`assistant-msg-${m.kind}`"
        >
          <div class="asst-msg__bubble">
            <template v-if="m.streaming && !m.text">
              <AiProgressLine :stage="m.stage ?? 'reading'" :since="m.since ?? Date.now()" :reading="m.reading" />
            </template>
            <template v-else-if="m.role === 'bot'">
              <template v-for="(s, i) in segment(m.text, exists)" :key="i">
                <button v-if="s.kind === 'task'" type="button" class="asst-code" @click="openTask(s.code)">{{ s.title ?? s.code }}</button>
                <strong v-else-if="s.kind === 'bold'">{{ s.text }}</strong>
                <template v-else>{{ s.text }}</template>
              </template>
              <span v-if="m.streaming" class="asst-caret" aria-hidden="true" />
              <AiProgressLine v-if="m.streaming && m.stage" :stage="m.stage" :since="m.since ?? Date.now()" :reading="m.reading" />
              <small v-else-if="m.checking && m.text" class="asst-msg__hint" data-test="assistant-checking">Đang soát với dữ liệu…</small>
            </template>
            <template v-else>{{ m.text }}</template>

            <AssistantActionCard
              v-if="m.action"
              :action="m.action"
              :people="assistant.assignable()"
              @confirm="(c) => assistant.confirmAction(m.id, c)"
              @cancel="assistant.cancelAction(m.id)"
              @edit="(c) => assistant.editAction(m.id, c)"
              @open="openGroup"
            />

            <ul v-if="m.tasks?.length" class="asst-tasks">
              <li v-for="t in m.tasks" :key="t.id">
                <button type="button" class="asst-task" data-test="assistant-task" @click="openTask(t.code)">
                  <span class="asst-task__title">
                    {{ t.title }}
                    <small v-if="t.note" class="asst-task__note">{{ t.note }}</small>
                  </span>
                  <span class="asst-task__due" :class="`is-${t.tone}`">{{ t.due }}</span>
                </button>
              </li>
            </ul>
          </div>
        </div>
      </div>

      <div class="asst-panel__chips" role="group" aria-label="Câu hỏi nhanh">
        <button v-for="k in QUICK" :key="k" type="button" class="asst-chip" :data-test="`assistant-quick-${k}`" @click="quick(k)">
          {{ QUICK_LABELS[k] }}
        </button>
        <button
          v-for="q in AI_SUGGESTIONS"
          :key="q"
          type="button"
          class="asst-chip asst-chip--ai"
          :disabled="busy"
          title="Hỏi AI"
          @click="suggest(q)"
        >
          ✦ {{ q }}
        </button>
        <button type="button" class="asst-chip" title="Ví dụ: tạo việc Viết báo cáo hạn thứ 6 giao cho Huy · chia nhỏ việc Viết báo cáo · tạo nhóm chat Ôn thi với Huy · tạo kênh tài liệu · đặt lịch họp 9h thứ 6" data-test="assistant-hint-command" @click="hintCommand">
          + Nhờ làm giúp
        </button>
      </div>

      <form class="asst-panel__form" @submit.prevent="send">
        <textarea
          ref="inputEl"
          v-model="input"
          rows="1"
          maxlength="1500"
          placeholder="Hỏi, hoặc nhờ tạo việc, chia việc, tạo nhóm…"
          aria-label="Câu hỏi cho trợ lý"
          data-test="assistant-input"
          @keydown="onKeydown"
        />
        <button v-if="busy" type="button" class="asst-send is-stop" aria-label="Dừng trả lời" title="Dừng" data-test="assistant-stop" @click="assistant.stop()">
          <span class="asst-stop" />
        </button>
        <button v-else type="submit" class="asst-send" :disabled="!input.trim()" aria-label="Gửi" title="Gửi (Enter)" data-test="assistant-send">
          <AppIcon name="send" :size="18" />
        </button>
      </form>
    </section>
  </Transition>
</template>

<style scoped>
.asst-bot {
  position: fixed;
  top: 0;
  left: 0;
  z-index: 48; /* trên ngăn chi tiết công việc (46), dưới hộp thoại (50) */
  width: v-bind(sizePx);
  height: v-bind(sizePx);
  padding: 0;
  border: 0;
  border-radius: 50%;
  background: transparent;
  cursor: grab;
  touch-action: none;
  user-select: none;
  transition: transform 0.28s cubic-bezier(0.2, 0.9, 0.3, 1.2);
  filter: drop-shadow(0 10px 18px rgb(0 0 0 / 0.45));
}
.asst-bot.is-dragging {
  cursor: grabbing;
  transition: none;
}
.asst-bot:focus-visible {
  outline: 3px solid var(--ws-accent);
  outline-offset: 4px;
}
.asst-bot__img {
  width: 100%;
  height: 100%;
  object-fit: contain;
  pointer-events: none;
  animation: asst-bob 3.2s ease-in-out infinite;
}
.asst-bot:hover .asst-bot__img,
.asst-bot.is-open .asst-bot__img {
  animation-play-state: paused;
  transform: scale(1.06);
}
.asst-bot__badge {
  position: absolute;
  top: -2px;
  right: -2px;
  min-width: 20px;
  height: 20px;
  padding: 0 5px;
  border: 2px solid var(--ws-bg);
  border-radius: 999px;
  background: var(--ws-danger-fill);
  color: var(--ws-on-danger);
  font-size: 0.72rem;
  font-weight: 700;
  line-height: 16px;
}
@keyframes asst-bob {
  0%,
  100% {
    transform: translateY(0);
  }
  50% {
    transform: translateY(-4px);
  }
}

.asst-panel {
  position: fixed;
  z-index: 49;
  display: flex;
  flex-direction: column;
  width: 380px;
  overflow: hidden;
  border: 1px solid var(--ws-border-strong);
  border-radius: var(--ws-radius);
  background: var(--ws-surface);
  color: var(--ws-text);
  box-shadow: var(--ws-shadow);
}
.asst-panel.is-mobile {
  inset: 0;
  width: auto;
  height: auto;
  border-radius: 0;
}

.asst-panel__head {
  display: flex;
  align-items: center;
  gap: 0.6rem;
  padding: 0.75rem 0.75rem 0.75rem 1rem;
  border-bottom: 1px solid var(--ws-border);
  background: var(--ws-surface-2);
}
.asst-panel__avatar {
  width: 34px;
  height: 34px;
  object-fit: contain;
}
.asst-panel__title {
  display: flex;
  flex: 1;
  flex-direction: column;
  min-width: 0;
  line-height: 1.25;
}
.asst-panel__title strong {
  font-size: 0.95rem;
}
.asst-panel__title span {
  color: var(--ws-text-3);
  font-size: 0.76rem;
}
.asst-panel__title span.is-busy {
  color: var(--ws-accent-text);
}
.asst-icon {
  display: grid;
  place-items: center;
  width: 32px;
  height: 32px;
  border: 0;
  border-radius: 10px;
  background: transparent;
  color: var(--ws-text-2);
  cursor: pointer;
}
.asst-icon:hover {
  background: var(--ws-surface-3);
  color: var(--ws-text);
}

.asst-panel__list {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: 0.65rem;
  padding: 1rem;
  overflow-y: auto;
  scrollbar-width: thin;
  scrollbar-color: var(--ws-surface-3) transparent;
  overscroll-behavior: contain;
}
.asst-msg {
  display: flex;
}
.asst-msg--user {
  justify-content: flex-end;
}
.asst-msg__bubble {
  max-width: 88%;
  padding: 0.6rem 0.8rem;
  border-radius: 14px;
  font-size: 0.88rem;
  line-height: 1.5;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}
.asst-msg--bot .asst-msg__bubble {
  border-top-left-radius: 4px;
  background: var(--ws-surface-2);
}
.asst-msg--user .asst-msg__bubble {
  border-top-right-radius: 4px;
  background: var(--ws-accent-grad);
  color: var(--ws-on-accent);
}
.asst-msg.is-error .asst-msg__bubble {
  border: 1px solid color-mix(in srgb, var(--ws-danger) 45%, transparent);
  background: color-mix(in srgb, var(--ws-danger) 12%, var(--ws-surface-2));
}
.asst-msg__hint {
  display: block;
  margin-top: 0.3rem;
  color: var(--ws-text-3);
  font-size: 0.75rem;
}

.asst-code {
  padding: 0 0.3rem;
  border: 0;
  border-radius: 6px;
  background: var(--ws-accent-soft);
  color: var(--ws-accent-text);
  font: inherit;
  font-weight: 600;
  cursor: pointer;
}
.asst-code:hover {
  text-decoration: underline;
}

.asst-tasks {
  display: flex;
  flex-direction: column;
  gap: 0.35rem;
  margin: 0.55rem 0 0;
  padding: 0;
  list-style: none;
  white-space: normal;
}
.asst-task {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  width: 100%;
  padding: 0.45rem 0.55rem;
  border: 1px solid var(--ws-border);
  border-radius: 10px;
  background: var(--ws-surface);
  color: var(--ws-text);
  font: inherit;
  font-size: 0.83rem;
  text-align: left;
  cursor: pointer;
}
.asst-task:hover {
  border-color: var(--ws-accent);
}
.asst-task__title {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.asst-task__note {
  display: block;
  overflow: hidden;
  text-overflow: ellipsis;
  color: var(--ws-text-2);
  font-size: 0.72rem;
}
.asst-task__due {
  flex-shrink: 0;
  color: var(--ws-text-2);
  font-size: 0.75rem;
}
.asst-task__due.is-overdue {
  color: var(--ws-danger);
  font-weight: 600;
}
.asst-task__due.is-today,
.asst-task__due.is-soon {
  color: var(--ws-warning);
}

.asst-msg.is-checking .asst-msg__bubble {
  opacity: 0.6;
}
.asst-typing {
  display: inline-flex;
  gap: 4px;
  padding: 0.2rem 0;
}
.asst-typing i {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  background: var(--ws-text-3);
  animation: asst-dot 1.2s infinite ease-in-out;
}
.asst-typing i:nth-child(2) {
  animation-delay: 0.15s;
}
.asst-typing i:nth-child(3) {
  animation-delay: 0.3s;
}
@keyframes asst-dot {
  0%,
  80%,
  100% {
    opacity: 0.3;
    transform: translateY(0);
  }
  40% {
    opacity: 1;
    transform: translateY(-3px);
  }
}
.asst-caret {
  display: inline-block;
  width: 7px;
  height: 1em;
  margin-left: 2px;
  vertical-align: text-bottom;
  background: var(--ws-accent-text);
  animation: asst-blink 1s steps(2) infinite;
}
@keyframes asst-blink {
  50% {
    opacity: 0;
  }
}

/* Một hàng cuộn ngang: không chiếm chỗ của khung tin nhắn */
.asst-panel__chips {
  display: flex;
  flex-shrink: 0;
  gap: 0.4rem;
  padding: 0.6rem 1rem 0.15rem;
  overflow-x: auto;
  border-top: 1px solid var(--ws-border);
  scrollbar-width: none;
  mask-image: linear-gradient(90deg, #000 85%, transparent);
}
.asst-panel__chips::-webkit-scrollbar {
  display: none;
}
.asst-chip {
  flex-shrink: 0;
  white-space: nowrap;
  padding: 0.32rem 0.7rem;
  border: 1px solid var(--ws-border-strong);
  border-radius: 999px;
  background: transparent;
  color: var(--ws-text-2);
  font: inherit;
  font-size: 0.78rem;
  cursor: pointer;
}
.asst-chip:hover:not(:disabled) {
  border-color: var(--ws-accent);
  color: var(--ws-text);
}
.asst-chip--ai {
  border-color: color-mix(in srgb, var(--ws-accent) 45%, transparent);
  color: var(--ws-accent-text);
}
.asst-chip:disabled {
  opacity: 0.5;
  cursor: not-allowed;
}

.asst-panel__form {
  display: flex;
  flex-shrink: 0;
  align-items: flex-end;
  gap: 0.5rem;
  padding: 0.7rem 1rem 0.9rem;
}
.asst-panel__form textarea {
  flex: 1;
  max-height: 120px;
  min-height: 40px;
  padding: 0.55rem 0.75rem;
  border: 1px solid var(--ws-border-strong);
  border-radius: 12px;
  background: var(--ws-bg);
  color: var(--ws-text);
  font: inherit;
  font-size: 0.88rem;
  field-sizing: content;
  resize: none;
}
.asst-panel__form textarea:focus {
  border-color: var(--ws-accent);
  outline: none;
}
.asst-send {
  display: grid;
  flex-shrink: 0;
  place-items: center;
  width: 40px;
  height: 40px;
  border: 0;
  border-radius: 12px;
  background: var(--ws-accent-grad);
  color: var(--ws-on-accent);
  cursor: pointer;
}
.asst-send:disabled {
  opacity: 0.45;
  cursor: not-allowed;
}
.asst-send.is-stop {
  background: var(--ws-surface-3);
}
.asst-stop {
  width: 12px;
  height: 12px;
  border-radius: 3px;
  background: var(--ws-text);
}

.sr-only {
  position: absolute;
  width: 1px;
  height: 1px;
  overflow: hidden;
  clip: rect(0 0 0 0);
  white-space: nowrap;
}

.asst-pop-enter-active,
.asst-pop-leave-active {
  transition:
    opacity 0.16s ease,
    transform 0.16s ease;
}
.asst-pop-enter-from,
.asst-pop-leave-to {
  opacity: 0;
  transform: translateY(8px) scale(0.98);
}

@media (prefers-reduced-motion: reduce) {
  .asst-bot,
  .asst-bot__img,
  .asst-typing i,
  .asst-caret {
    animation: none;
    transition: none;
  }
}
</style>
