<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue'
import AppIcon from '@/shared/components/AppIcon.vue'

/** Xem ảnh đính kèm cỡ lớn. Bấm ảnh để phóng to / thu về, có nút tải xuống riêng. */
defineProps<{ src: string; name: string; size?: string }>()
const emit = defineEmits<{ close: []; download: [] }>()

const zoomed = ref(false)
const zoomWidth = ref(0)
const img = ref<HTMLImageElement | null>(null)
const closeBtn = ref<HTMLButtonElement | null>(null)

/** Phóng to: cỡ gốc của ảnh, nhưng ít nhất gấp đôi cỡ đang hiện (ảnh nhỏ vẫn to lên). */
function toggleZoom(): void {
  const el = img.value
  if (!zoomed.value && el) zoomWidth.value = Math.max(el.naturalWidth, el.clientWidth * 2)
  zoomed.value = !zoomed.value
}

function onKey(e: KeyboardEvent): void {
  if (e.key === 'Escape') emit('close')
}

onMounted(() => {
  document.addEventListener('keydown', onKey)
  closeBtn.value?.focus()
})
onBeforeUnmount(() => document.removeEventListener('keydown', onKey))
</script>

<template>
  <Teleport to="body">
    <div class="lb" role="dialog" aria-modal="true" :aria-label="`Xem ảnh ${name}`" data-test="image-lightbox" @click.self="emit('close')">
      <header class="lb__bar">
        <div class="lb__info">
          <strong>{{ name }}</strong>
          <small v-if="size">{{ size }}</small>
        </div>
        <button type="button" class="lb__btn" :title="zoomed ? 'Thu về' : 'Phóng to'" @click="toggleZoom">
          <AppIcon :name="zoomed ? 'arrow-down' : 'search'" :size="18" />
          <span>{{ zoomed ? 'Thu về' : 'Phóng to' }}</span>
        </button>
        <button type="button" class="lb__btn lb__btn--primary" data-test="lightbox-download" @click="emit('download')">
          <AppIcon name="download" :size="18" />
          <span>Tải xuống</span>
        </button>
        <button ref="closeBtn" type="button" class="lb__btn lb__btn--icon" title="Đóng (Esc)" aria-label="Đóng" @click="emit('close')">
          <AppIcon name="x" :size="20" />
        </button>
      </header>
      <div class="lb__stage" :class="{ 'is-zoomed': zoomed }" @click.self="emit('close')">
        <img
          ref="img"
          :src="src"
          :alt="name"
          class="lb__img"
          :class="{ 'is-zoomed': zoomed }"
          :style="zoomed && zoomWidth ? { width: `${zoomWidth}px` } : undefined"
          data-test="lightbox-image"
          @click="toggleZoom"
        />
      </div>
    </div>
  </Teleport>
</template>

<style scoped>
.lb {
  position: fixed;
  inset: 0;
  z-index: 1000;
  display: flex;
  flex-direction: column;
  background: rgb(0 0 0 / 0.86);
}

.lb__bar {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  padding: 0.75rem 1rem;
  color: #fff;
}

.lb__info {
  display: flex;
  flex: 1;
  flex-direction: column;
  min-width: 0;
}

.lb__info strong {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  font-size: 0.9375rem;
}

.lb__info small {
  color: rgb(255 255 255 / 0.65);
  font-size: 0.75rem;
}

.lb__btn {
  display: inline-flex;
  align-items: center;
  gap: 0.375rem;
  padding: 0.5rem 0.75rem;
  border: 1px solid rgb(255 255 255 / 0.2);
  border-radius: 0.5rem;
  background: rgb(255 255 255 / 0.08);
  color: #fff;
  font-size: 0.875rem;
  cursor: pointer;
}

.lb__btn:hover,
.lb__btn:focus-visible {
  background: rgb(255 255 255 / 0.18);
}

.lb__btn--primary {
  border-color: var(--ws-accent, #7060fa);
  background: var(--ws-accent, #7060fa);
}

.lb__btn--primary:hover,
.lb__btn--primary:focus-visible {
  background: var(--ws-accent, #7060fa);
  filter: brightness(1.12);
}

.lb__btn--icon {
  padding: 0.5rem;
}

.lb__stage {
  display: flex;
  flex: 1;
  align-items: center;
  justify-content: center;
  min-height: 0;
  padding: 0 1rem 1rem;
  overflow: hidden;
}

.lb__stage.is-zoomed {
  align-items: flex-start;
  justify-content: flex-start;
  overflow: auto;
}

.lb__img {
  max-width: 100%;
  max-height: 100%;
  border-radius: 0.5rem;
  object-fit: contain;
  cursor: zoom-in;
}

.lb__img.is-zoomed {
  max-width: none;
  max-height: none;
  margin: auto;
  cursor: zoom-out;
}

@media (max-width: 640px) {
  .lb__btn span {
    display: none;
  }
}
</style>
