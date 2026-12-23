<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { taskLabel } from '../taskNames'
import AppIcon from '@/shared/components/AppIcon.vue'
import { useToast } from '../../composables/useToast'
import type { AiFeasibility } from '../../types'
import { analyzeTask, analyzing, describeAiError, fetchAnalysis, httpStatus, isServerTask, openTasksOf } from '../aiService'
import { formatStamp } from '../taskFormat'
import { useTasks } from '../taskStore'

const props = defineProps<{ taskId: string }>()

const store = useTasks()
const toast = useToast()

const task = computed(() => store.taskById(props.taskId))
const ai = computed(() => task.value?.ai ?? null)
const busy = computed(() => analyzing.has(props.taskId))
const error = ref('')

const FEASIBILITY: Record<AiFeasibility, { label: string; tone: string }> = {
  high: { label: 'Khả thi cao', tone: 'good' },
  medium: { label: 'Khả thi vừa', tone: 'mid' },
  low: { label: 'Khó kịp hạn', tone: 'bad' },
}

const hoursText = computed(() => {
  const h = ai.value?.estimatedHours
  return h == null ? '' : `≈ ${h.toLocaleString('vi-VN', { maximumFractionDigits: 1 })} giờ`
})

const vague = computed(() => {
  const t = task.value
  return !!t && !t.description.trim() && t.title.trim().split(/\s+/).length < 4
})

/** AI đang tự phân tích việc này trên máy chủ (chạy nền): hỏi lại sau ít giây để hiện kết quả. */
const autoPending = ref(false)
let poll: ReturnType<typeof setTimeout> | null = null
const stopPoll = () => {
  if (poll) clearTimeout(poll)
  poll = null
}
onBeforeUnmount(stopPoll)

async function run(silent = false): Promise<void> {
  const t = task.value
  if (!t || busy.value) return
  error.value = ''
  // Không mô tả và tên quá ngắn thì AI chỉ có thể bịa: nhắc ngay, khỏi gọi máy chủ
  if (vague.value) {
    if (!silent) error.value = 'Việc này quá chung chung. Hãy thêm mô tả để AI phân tích chính xác hơn.'
    return
  }
  analyzing.add(t.id)
  try {
    const result = await analyzeTask(t, openTasksOf(t, store.tasks.value))
    store.setAiAnalysis(t.id, result)
    autoPending.value = false
    if (!silent) toast.show(`AI đã phân tích xong ${taskLabel(t)}.`)
  } catch (e) {
    // AI đang tự phân tích đúng việc này: chờ kết quả thay vì báo lỗi
    if (httpStatus(e) === 409 && isServerTask(t)) {
      autoPending.value = true
      schedule(t.id)
    } else error.value = describeAiError(e)
  } finally {
    analyzing.delete(t.id)
  }
}

/** Mở việc ra: lấy kết quả AI đã lưu (do ai đó bấm hoặc AI tự phân tích); chưa có thì AI tự phân tích ngay. */
async function load(id: string): Promise<void> {
  stopPoll()
  const t = store.taskById(id)
  if (!t || !isServerTask(t)) return
  try {
    const { ai: saved, pending } = await fetchAnalysis(t)
    if (props.taskId !== id) return
    if (saved) store.setAiAnalysis(id, saved)
    autoPending.value = pending
    if (pending) schedule(id)
    else if (!saved && t.status !== 'done') void run(true)
  } catch {
    /* không tải được thì vẫn bấm phân tích tay được */
  }
}

function schedule(id: string): void {
  stopPoll()
  poll = setTimeout(() => {
    if (props.taskId === id) void load(id)
  }, 8000)
}

watch(() => props.taskId, (id) => void load(id), { immediate: true })

const solutions = computed(() => ai.value?.solutions ?? [])

/* ---------------- Biến bước gợi ý thành việc con ---------------- */

const existing = computed(() => new Set((task.value?.subtasks ?? []).map((s) => s.title)))
const isAdded = (step: string) => existing.value.has(step.slice(0, 200))
const remaining = computed(() => (ai.value?.steps ?? []).filter((s) => !isAdded(s)))

// Gọi API (addSubtaskRemote): việc con lưu lên máy chủ, cả nhóm thấy và không mất khi tải lại trang
const adding = ref(false)

async function addStep(step: string): Promise<void> {
  const t = task.value
  if (!t || isAdded(step) || adding.value) return
  adding.value = true
  const r = await store.addSubtaskRemote(t.id, step)
  adding.value = false
  if (!r.ok) toast.show(r.error, 'error')
}

async function addAll(): Promise<void> {
  const t = task.value
  if (!t || adding.value) return
  adding.value = true
  let added = 0
  for (const step of [...remaining.value]) {
    const r = await store.addSubtaskRemote(t.id, step)
    if (!r.ok) {
      toast.show(r.error, 'error')
      break
    }
    added++
  }
  adding.value = false
  if (added) toast.show(`Đã thêm ${added} việc con.`)
}
</script>

<template>
  <section v-if="task" class="ai" data-test="ai-panel">
    <div class="ai__head">
      <h3 class="ai__title"><AppIcon name="sparkles" :size="14" :stroke-width="2.2" /> Phân tích bằng AI</h3>
      <button
        type="button"
        class="tk-btn tk-btn--sm"
        :class="{ 'tk-btn--primary': !ai }"
        :disabled="busy"
        :aria-busy="busy"
        data-test="ai-analyze"
        @click="run()"
      >
        <span v-if="busy" class="ai__spin" aria-hidden="true" />
        <AppIcon v-else name="sparkles" :size="15" />
        {{ busy ? 'Đang phân tích…' : ai ? 'Phân tích lại' : 'AI phân tích' }}
      </button>
    </div>

    <p v-if="autoPending && !busy" class="ai__hint" role="status" data-test="ai-auto">
      AI đang tự phân tích việc này, kết quả sẽ hiện ở đây sau ít giây.
    </p>
    <p v-if="busy" class="ai__hint" role="status" data-test="ai-busy">
      AI đang đọc việc này. Model chạy trên máy có thể mất đến 1 phút; bạn có thể đóng ngăn này, kết quả vẫn được lưu lại.
    </p>
    <p v-else-if="!ai && !error" class="ai__hint">AI ước lượng thời gian, đánh giá khả năng kịp hạn chót, gợi ý các bước làm và giải pháp cho khó khăn có thể gặp.</p>

    <p v-if="error" class="ai__error" role="alert" data-test="ai-error">{{ error }}</p>

    <div v-if="ai" class="ai__result" :class="{ 'is-stale': busy }" data-test="ai-result">
      <div class="ai__chips">
        <span class="ai__chip" data-test="ai-hours"><AppIcon name="clock" :size="14" /> {{ hoursText }}</span>
        <span class="ai__chip" :class="`is-${FEASIBILITY[ai.feasibility].tone}`" data-test="ai-feasibility">
          {{ FEASIBILITY[ai.feasibility].label }}
        </span>
      </div>

      <p class="ai__reason">{{ ai.reason }}</p>

      <p v-if="ai.outdated" class="ai__hint" data-test="ai-outdated">
        Nội dung việc đã đổi sau lần phân tích này; AI sẽ tự phân tích lại, hoặc bấm Phân tích lại.
      </p>

      <ol class="ai__steps" data-test="ai-steps">
        <li v-for="(step, i) in ai.steps" :key="i" class="ai__step" :class="{ 'is-added': isAdded(step) }">
          <span class="ai__no">{{ i + 1 }}</span>
          <span class="ai__text">{{ step }}</span>
          <button
            type="button"
            class="ai__add"
            :disabled="isAdded(step)"
            :aria-label="isAdded(step) ? 'Đã thêm làm việc con' : `Thêm làm việc con: ${step}`"
            :title="isAdded(step) ? 'Đã thêm làm việc con' : 'Thêm làm việc con'"
            data-test="ai-add-step"
            @click="addStep(step)"
          >
            <AppIcon :name="isAdded(step) ? 'check' : 'plus'" :size="14" :stroke-width="2.6" />
          </button>
        </li>
      </ol>

      <div v-if="solutions.length" class="ai__solutions" data-test="ai-solutions">
        <h4 class="ai__sub"><AppIcon name="alert" :size="14" /> Khó khăn &amp; giải pháp</h4>
        <ul>
          <li v-for="(s, i) in solutions" :key="i" class="ai__sol" :class="{ 'is-data': s.fromData }" data-test="ai-solution">
            <p class="ai__problem">
              <span v-if="s.fromData" class="ai__tag" title="Tính từ hạn chót và khối lượng việc thật, không phải AI đoán">Từ dữ liệu</span>
              {{ s.problem }}
            </p>
            <p class="ai__fix">→ {{ s.solution }}</p>
          </li>
        </ul>
      </div>

      <div class="ai__foot">
        <button v-if="remaining.length" type="button" class="link-btn" data-test="ai-add-all" @click="addAll">
          <AppIcon name="plus" :size="16" :stroke-width="2.4" /> Thêm {{ remaining.length === ai.steps.length ? 'tất cả' : `${remaining.length} bước còn lại` }} làm việc con
        </button>
        <span class="ai__meta">Gợi ý của AI ({{ ai.model }}) · {{ formatStamp(ai.at) }} · chỉ mang tính tham khảo</span>
      </div>
    </div>
  </section>
</template>

<style scoped>
.ai {
  padding-top: 1.25rem;
}

.ai__head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 0.75rem;
  margin-bottom: 0.625rem;
}

.ai__title {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  margin: 0;
  color: var(--ws-text-3);
  font-size: 0.75rem;
  font-weight: 700;
  letter-spacing: 0.05em;
  text-transform: uppercase;
}

.ai__hint {
  margin: 0;
  color: var(--ws-text-3);
  font-size: 0.84375rem;
  line-height: 1.5;
}

.ai__error {
  margin: 0.5rem 0 0;
  padding: 0.5rem 0.75rem;
  border-radius: 0.5rem;
  background: color-mix(in srgb, var(--ws-danger) 14%, transparent);
  color: var(--ws-danger);
  font-size: 0.84375rem;
  line-height: 1.5;
}

.ai__spin {
  width: 0.9rem;
  height: 0.9rem;
  border: 2px solid currentColor;
  border-right-color: transparent;
  border-radius: 50%;
}

@media (prefers-reduced-motion: no-preference) {
  .ai__spin {
    animation: ai-spin 0.8s linear infinite;
  }
}

@keyframes ai-spin {
  to {
    transform: rotate(360deg);
  }
}

.ai__result {
  margin-top: 0.75rem;
  padding: 0.875rem 1rem;
  border: 1px solid var(--ws-border-strong);
  border-radius: 0.75rem;
  background: var(--ws-surface-2);
}

.ai__result.is-stale {
  opacity: 0.55;
}

.ai__chips {
  display: flex;
  flex-wrap: wrap;
  gap: 0.5rem;
}

.ai__chip {
  display: inline-flex;
  align-items: center;
  gap: 0.375rem;
  padding: 0.1875rem 0.625rem;
  border-radius: 999px;
  background: var(--ws-surface-3);
  color: var(--ws-text);
  font-size: 0.8125rem;
  font-weight: 600;
}

.ai__chip.is-good {
  background: color-mix(in srgb, var(--st-done) 18%, transparent);
  color: var(--st-done-text);
}

.ai__chip.is-mid {
  background: color-mix(in srgb, var(--st-todo-text) 18%, transparent);
  color: var(--st-todo-text);
}

.ai__chip.is-bad {
  background: color-mix(in srgb, var(--ws-danger) 18%, transparent);
  color: var(--ws-danger);
}

.ai__reason {
  margin: 0.625rem 0 0;
  color: var(--ws-text-2);
  font-size: 0.875rem;
  line-height: 1.55;
}

.ai__steps {
  display: flex;
  flex-direction: column;
  gap: 0.125rem;
  margin: 0.75rem 0 0;
  padding: 0;
  list-style: none;
}

.ai__step {
  display: flex;
  align-items: flex-start;
  gap: 0.625rem;
  padding: 0.3125rem 0.375rem;
  margin: 0 -0.375rem;
  border-radius: 0.5rem;
}

.ai__step:hover {
  background: var(--ws-surface-3);
}

.ai__no {
  flex: none;
  display: grid;
  place-items: center;
  width: 1.375rem;
  height: 1.375rem;
  margin-top: 0.0625rem;
  border-radius: 50%;
  background: var(--ws-accent-soft);
  color: var(--ws-accent-text);
  font-size: 0.75rem;
  font-weight: 700;
}

.ai__text {
  flex: 1;
  min-width: 0;
  color: var(--ws-text);
  font-size: 0.875rem;
  line-height: 1.5;
  overflow-wrap: anywhere;
}

.ai__step.is-added .ai__text {
  color: var(--ws-text-3);
}

.ai__add {
  flex: none;
  display: grid;
  place-items: center;
  width: 1.625rem;
  height: 1.625rem;
  padding: 0;
  border: 1px dashed var(--ws-border-strong);
  border-radius: 50%;
  background: none;
  color: var(--ws-text-2);
  cursor: pointer;
}

.ai__add:hover:not(:disabled) {
  border-color: var(--ws-accent);
  color: var(--ws-accent-text);
}

.ai__add:disabled {
  border-style: solid;
  border-color: var(--st-done);
  color: var(--st-done-text);
  cursor: default;
}

.ai__solutions {
  margin-top: 12px;
}
.ai__solutions ul {
  margin: 0;
  padding: 0;
  list-style: none;
  display: grid;
  gap: 8px;
}
.ai__sub {
  display: flex;
  align-items: center;
  gap: 6px;
  margin: 0 0 8px;
  font-size: 13px;
  font-weight: 650;
}
.ai__sol {
  padding: 8px 10px;
  border-radius: 8px;
  background: var(--surface-2, rgba(127, 127, 127, 0.08));
  border-left: 3px solid var(--accent, #7c6cff);
}
.ai__sol.is-data {
  border-left-color: var(--warning, #f0a020);
}
.ai__problem,
.ai__fix {
  margin: 0;
  font-size: 13px;
  line-height: 1.45;
}
.ai__fix {
  margin-top: 2px;
  color: var(--text-2, inherit);
}
.ai__tag {
  display: inline-block;
  margin-right: 4px;
  padding: 0 6px;
  border-radius: 999px;
  font-size: 11px;
  font-weight: 600;
  background: rgba(240, 160, 32, 0.16);
  color: var(--warning, #f0a020);
}
.ai__foot {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: 0.375rem;
  margin-top: 0.625rem;
  padding-top: 0.625rem;
  border-top: 1px solid var(--ws-border-strong);
}

.ai__meta {
  color: var(--ws-text-3);
  font-size: 0.75rem;
}

.link-btn {
  display: inline-flex;
  align-items: center;
  gap: 0.5rem;
  padding: 0.25rem 0.5rem;
  margin-left: -0.5rem;
  border: 0;
  border-radius: 0.5rem;
  background: none;
  color: var(--ws-accent-text);
  font: inherit;
  font-size: 0.875rem;
  font-weight: 600;
  cursor: pointer;
}

.link-btn:hover {
  background: var(--ws-accent-soft);
}
</style>
