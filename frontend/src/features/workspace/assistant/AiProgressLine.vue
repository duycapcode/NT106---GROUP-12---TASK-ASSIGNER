<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue'
import { progressLabel, type AiStage } from './aiProgress'

/* Dòng "AI đang làm gì" kèm số giây, thay cho một chữ "Đang trả lời…" chung chung. */
const props = defineProps<{ stage: AiStage; since: number; reading?: string }>()

const now = ref(Date.now())
const timer = setInterval(() => (now.value = Date.now()), 1000)
onBeforeUnmount(() => clearInterval(timer))

const seconds = computed(() => Math.max(0, Math.floor((now.value - props.since) / 1000)))
const label = computed(() => (props.stage === 'reading' && props.reading ? props.reading : progressLabel(props.stage)))
</script>

<template>
  <small class="ai-progress" role="status" aria-live="polite" data-test="ai-progress" :data-stage="stage">
    <span class="ai-progress__dots" aria-hidden="true"><i /><i /><i /></span>
    <span>{{ label }}</span>
    <span class="ai-progress__time">{{ seconds }} giây</span>
  </small>
</template>

<style scoped>
.ai-progress {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  margin-top: 4px;
  color: var(--text-3, #9aa1b3);
  font-size: 12.5px;
}
.ai-progress__time {
  font-variant-numeric: tabular-nums;
  opacity: 0.7;
}
.ai-progress__dots {
  display: inline-flex;
  gap: 3px;
}
.ai-progress__dots i {
  width: 5px;
  height: 5px;
  border-radius: 50%;
  background: currentColor;
  animation: ai-progress-blink 1.2s infinite ease-in-out;
}
.ai-progress__dots i:nth-child(2) {
  animation-delay: 0.2s;
}
.ai-progress__dots i:nth-child(3) {
  animation-delay: 0.4s;
}
@keyframes ai-progress-blink {
  0%,
  80%,
  100% {
    opacity: 0.25;
  }
  40% {
    opacity: 1;
  }
}
@media (prefers-reduced-motion: reduce) {
  .ai-progress__dots i {
    animation: none;
    opacity: 0.6;
  }
}
</style>
